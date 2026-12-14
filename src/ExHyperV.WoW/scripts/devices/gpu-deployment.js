import { getVmExpectedLinuxArch, inspectLocalLinuxPvBundle } from './gpu-linux-bundle.js';
import { escapeDeviceHtml, formatStorageFileName, renderDeviceStepIconHtml, renderStorageInlineBannerHtml } from './shared.js';
import { t, tf } from '../i18n.js';

export function renderGpuDeployment({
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
}) {
  ctx.setPageTabsTrailingAction?.('', null);
  const deployMode = state.gpuDeployMode || 'add-with-drivers';
  const isQuotaOnlyMode = deployMode === 'apply-quota' || deployMode === 'remove-quota';
  const hasQuotaStep = Boolean(!isNpuTab && (isQuotaOnlyMode || state.gpuDeployQuotaContext));
  const driverStepLabel = getDriverStepLabel(deployMode);
  const decision = state.gpuDeployDecision || 'Running';
  const activeBundleSource = state.gpuLinuxBundleSource || 'online';
  const steps = isLiveMode && Array.isArray(state.gpuDeployLiveSteps) && state.gpuDeployLiveSteps.length > 0
    ? state.gpuDeployLiveSteps.map((s) => s.name)
    : getDeployStepsForMode(deployMode, state.gpuDeployTargetOs, activeBundleSource, isNpuTab, hasQuotaStep);
  const activeIdx = isLiveMode && Array.isArray(state.gpuDeployLiveSteps)
    ? Math.max(0, state.gpuDeployLiveSteps.findIndex((s) => s.status === 'Running' || s.status === '1'))
    : getDeployActiveStepIdx(deployMode, decision, state.gpuDeploySimIdx, state.gpuDeployTargetOs, activeBundleSource, isNpuTab, hasQuotaStep);
  const activePartitions = isLiveMode && Array.isArray(state.gpuDeployLivePartitions)
    ? state.gpuDeployLivePartitions
    : INITIAL_GPU_PARTITIONS;
  const isDone =
    decision === 'Completed' ||
    decision === 'CompletedSkipped' ||
    decision === 'CompletedLinuxMount' ||
    decision === 'CompletedQuotaNotice';
  const isEligiblePartitionForMode = (p) =>
    isQuotaOnlyMode ? Boolean(p && !p.locked && p.osType === 'Windows') : isEligibleGpuPartition(p);

  let inlineActionsStep = '';
  let inlineActionsHtml = '';
  let inlineDecisionTargetStep = '';
  let decisionBoxHtml = '';
  let completionBoxHtml = '';

  const pendingDecision = isLiveMode
    ? (state.gpuDeployLiveSnap?.pendingDecision ?? state.gpuDeployLiveSnap?.PendingDecision ?? null)
    : null;
  const canGoBackDecision = isLiveMode
    ? Boolean(pendingDecision?.canGoBack ?? pendingDecision?.CanGoBack)
    : true;

  if (decision === 'PowerOff') {
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="gpuDecisionCancelBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="gpuDecisionPowerOffBtn" type="button">${t('关机并继续')}</button>`,
      null
    );
  } else if (decision === 'FallbackOptions') {
    const allowSkip = isLiveMode
      ? Boolean(pendingDecision?.allowSkipDriver ?? pendingDecision?.AllowSkipDriver ?? true)
      : deployMode !== 'update-drivers';
    const reselectBtnHtml = canGoBackDecision
      ? `<button class="winui-btn" id="gpuDecisionReselectPartBtn" type="button">${t('重选分区')}</button>`
      : '';
    const skipBtnHtml = allowSkip
      ? `<button class="winui-btn" id="gpuDecisionSkipDriversBtn" type="button">${t('跳过驱动')}</button>`
      : '';
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="gpuDecisionCancelBtn" type="button">${t('返回')}</button>${reselectBtnHtml}${skipBtnHtml}`,
      null
    );
  } else if (decision === 'FullFallback') {
    inlineDecisionTargetStep = driverStepLabel;
    const fb = state.gpuDeployFullFallback || {};
    const allowSkip = isLiveMode ? Boolean(fb.allowSkipDriver) : deployMode !== 'update-drivers';
    const bannerText = isNpuTab
      ? t('无法精确识别所选 NPU 需要的驱动。是否继续？')
      : t('无法精确识别所选显卡需要的驱动。是否继续？');
    decisionBoxHtml = renderStorageInlineBannerHtml({ severity: 'warning', text: bannerText }).replace(
      'class="winui-floating-banner is-inline',
      'style="margin-top:0;" class="winui-floating-banner is-inline'
    );
    const skipBtnHtml = allowSkip
      ? `<button class="winui-btn" id="gpuDecisionSkipDriversBtn" type="button">${t('跳过')}</button>`
      : '';
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="gpuDecisionCancelBtn" type="button">${t('返回')}</button>${skipBtnHtml}<button class="winui-btn accent" id="gpuDecisionFullSyncBtn" type="button">${t('继续')}</button>`,
      null
    );
  } else {
    ctx.setPageTabsTrailingAction?.('', null);
  }
  if (decision === 'SelectPartition') {
    inlineDecisionTargetStep = t('选择分区');
    const selectedPart =
      activePartitions.find((p) => p.id === state.gpuSelectedPartitionId) ||
      activePartitions.find(isEligiblePartitionForMode) ||
      activePartitions[0] ||
      null;
    if (selectedPart && selectedPart.id !== state.gpuSelectedPartitionId) {
      state.gpuSelectedPartitionId = selectedPart.id;
    }
    const partRows =
      activePartitions.length === 0
        ? `<div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);line-height:1.45;">${isQuotaOnlyMode ? t('仅支持未加密的 Windows 分区') : t('仅支持未加密的 Windows 或 Linux 分区')}</div>`
        : activePartitions.map((p, partIdx) => {
            const sel = (selectedPart?.id || '') === p.id;
            const isUnsupportedRow = !p.locked && (isQuotaOnlyMode ? p.osType !== 'Windows' : p.osType !== 'Windows' && p.osType !== 'Linux');
            const badgeText = p.locked
              ? t('需先解除 BitLocker')
              : isUnsupportedRow
                ? (isQuotaOnlyMode ? t('仅支持 Windows') : t('不支持'))
                : '';
            const helpText = p.locked
              ? t('分区已加密，请开机关闭 BitLocker 后重试')
              : isUnsupportedRow
                ? (isQuotaOnlyMode ? t('GPU 配额仅支持未加密的 Windows 系统分区') : t('仅支持未加密的 Windows 或 Linux 分区'))
                : '';
            const statusTag = badgeText
              ? `<span class="dev-picker-tag-wrap" data-stop-prop><span class="dev-picker-tag">${escapeDeviceHtml(badgeText)}</span><button class="setting-info-btn" style="width:22px;height:22px;min-width:22px;min-height:22px;padding:0;" data-info-desc="${escapeDeviceHtml(helpText)}" title="${escapeDeviceHtml(helpText)}" type="button"><span class="fi" style="font-size:13.5px;">&#xE946;</span></button></span>`
              : '';
            const partNumber = p.partitionNumber ?? partIdx + 1;
            const rawDiskLabel = String(p.diskLabel || '').trim();
            const safeDiskLabel = rawDiskLabel || (p.diskPath ? formatStorageFileName(p.diskPath, '--') : '--');
            const partSubtitle = tf('{0} 分区 {1}', t(safeDiskLabel), partNumber);
            return `
              <div class="dev-picker-row ${sel ? 'is-selected' : ''}" data-gpu-part="${escapeDeviceHtml(p.id)}">
                <span class="dev-radio"></span>
                <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">${p.locked ? '&#xE72E;' : '&#xEDA2;'}</span>
                <div style="min-width:0;">
                  <div style="font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(t(p.title))}</div>
                  <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;"${p.diskPath ? ` title="${escapeDeviceHtml(p.diskPath)}"` : ''}>${escapeDeviceHtml(partSubtitle)}</div>
                </div>
                <div style="display:flex;align-items:center;gap:8px;">
                  ${statusTag}
                  <span class="dev-status-muted">${escapeDeviceHtml(p.sizeText)}</span>
                </div>
              </div>
            `;
          }).join('');

    const isUnsupported = !isEligiblePartitionForMode(selectedPart);

    decisionBoxHtml = `
      <div class="dev-inline-decision">
        <div class="dev-picker-list">${partRows}</div>
      </div>
    `;
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="gpuDecisionPartNextBtn" type="button" ${isUnsupported ? 'disabled' : ''}>${t('继续')}</button>`,
      null
    );
  } else if (decision === 'SelectBundle') {
    inlineDecisionTargetStep = t('选择部署包');
    const bundleSource = state.gpuLinuxBundleSource || 'online';
    const localPath = String(state.gpuLinuxLocalBundlePath || '').trim();
    const hasZipExt = localPath.length > 0 && /\.zip$/i.test(localPath);
    const rawInspect = state.gpuLinuxBundleInspect;
    const inspectMatchesPath = Boolean(
      rawInspect &&
        (isLiveMode
          ? String(rawInspect.path ?? rawInspect.token ?? '').trim().toLowerCase() === localPath.toLowerCase()
          : state.gpuLinuxLocalFile
            ? true
            : String(rawInspect.path ?? rawInspect.token ?? '').trim().toLowerCase() === localPath.toLowerCase())
    );
    const inspectState = inspectMatchesPath ? rawInspect : null;
    let inspectBannerHtml = '';
    if (bundleSource === 'local') {
      if (localPath && !hasZipExt) {
        inspectBannerHtml = isLiveMode
          ? ''
          : renderStorageInlineBannerHtml({ severity: 'error', text: t('部署包文件需为 .zip 压缩包') });
      } else if (inspectState?.status === 'checking') {
        inspectBannerHtml = renderStorageInlineBannerHtml({ severity: 'info', text: t('正在校验部署包…') });
      } else if (inspectState?.status === 'error') {
        inspectBannerHtml = isLiveMode
          ? ''
          : renderStorageInlineBannerHtml({ severity: 'error', text: inspectState.error });
      } else if (inspectState?.status === 'valid') {
        const archText = inspectState.arch || 'x86_64';
        const verText = inspectState.version || '';
        const kCount = Number.isFinite(Number(inspectState.kernelCount)) ? Number(inspectState.kernelCount) : null;
        const summaryText = verText && kCount !== null
          ? tf('部署包校验通过（{0}，{1}，含 {2} 个内核模块）', archText, verText, kCount)
          : tf(
              '部署包校验通过（{0}{1}{2}）',
              archText,
              verText ? `，${verText}` : '',
              kCount !== null ? tf('，含 {0} 个内核模块', kCount) : ''
            );
        inspectBannerHtml = renderStorageInlineBannerHtml({
          severity: 'success',
          text: summaryText
        });
      }
    }
    const bundleNextDisabled =
      bundleSource === 'local' &&
      (isLiveMode
        ? !hasZipExt || !inspectState || inspectState.status !== 'valid'
        : !hasZipExt || (inspectState ? inspectState.status !== 'valid' : false));

    const sourceRowsHtml = `
      <div class="dev-picker-row ${bundleSource === 'online' ? 'is-selected' : ''}" data-gpu-bundle-src="online">
        <span class="dev-radio"></span>
        <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">&#xE753;</span>
        <div style="min-width:0;">
          <div style="display:flex;align-items:center;gap:6px;font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${t('在线获取')}</div>
          <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;">${t('自动下载最新部署包')}</div>
        </div>
      </div>
      <div class="dev-picker-row ${bundleSource === 'local' ? 'is-selected' : ''}" data-gpu-bundle-src="local">
        <span class="dev-radio"></span>
        <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">&#xE8B7;</span>
        <div style="min-width:0;">
          <div style="display:flex;align-items:center;gap:6px;font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${t('本地文件')}</div>
          <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;">${t('选择本地 .zip 部署包')}</div>
        </div>
      </div>
    `;

    const detailHtml =
      bundleSource === 'local'
        ? `
          <div class="dev-bundle-picker-sub">
            <div class="st-input-group">
              <input type="text" class="winui-textbox is-mono" id="gpuBundleLocalPathInput" value="${escapeDeviceHtml(state.gpuLinuxLocalBundlePath || '')}" placeholder="D:\\Downloads\\linuxpv-bundle-x86_64-v0.1.1.zip" />
              <button class="winui-btn" id="gpuBundleBrowseBtn" type="button">${t('浏览')}</button>
              <input type="file" id="gpuBundleFileInput" accept=".zip" hidden />
            </div>
            <div id="gpuBundleInspectHost">${inspectBannerHtml}</div>
          </div>
        `
        : '';

    decisionBoxHtml = `
      <div class="dev-inline-decision">
        <div class="dev-picker-list">${sourceRowsHtml}</div>
        ${detailHtml}
      </div>
    `;
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="gpuBackPartitionFromBundleBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="gpuBundleNextBtn" type="button" ${bundleNextDisabled ? 'disabled' : ''}>${t('继续')}</button>`,
      null
    );
  } else if (decision === 'CompletedLinuxMount') {
    const guestSetupCmd = isLiveMode
      ? getGuestSetupCommand(state.gpuDeployLiveSnap)
      : 'sudo mount -L GPUPV /mnt && sudo sh /mnt/setup';
    if (guestSetupCmd) {
      completionBoxHtml = `
        <div class="dev-inline-decision" style="border-color:color-mix(in srgb, var(--VmAccentBrush) 35%, transparent);margin:0 0 2px 0;">
          <div style="font-size:12.5px;color:var(--TextFillColorSecondaryBrush);">${t('启动虚拟机后，在终端运行以下命令完成驱动安装')}</div>
          <div class="dev-cmd-row">
            <div class="dev-cmd-box">
              <code class="dev-cmd-code">${escapeDeviceHtml(guestSetupCmd)}</code>
              <button class="dt-kv-head-copy" data-copy="${escapeDeviceHtml(guestSetupCmd)}" title="${t('复制命令')}" aria-label="${t('复制命令')}" type="button"><span class="fi" style="font-size:13px;">&#xE8C8;</span></button>
            </div>
          </div>
        </div>
      `;
    }
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="gpuLinuxFinishBtn" type="button">${t('返回')}</button>`,
      null
    );
  } else if (decision === 'CompletedQuotaNotice' && state.gpuDeployQuotaNotice) {
    const qn = state.gpuDeployQuotaNotice;
    completionBoxHtml = renderStorageInlineBannerHtml({
      severity: qn.severity || 'warning',
      text: qn.text || ''
    }).replace(
      'class="winui-floating-banner is-inline',
      'style="margin-top:0;" class="winui-floating-banner is-inline'
    );
  }

  let placedDecisionCard = false;
  const isLiveStepType = (liveStep, name, numStr) => {
    const raw = String(liveStep?.type ?? '');
    return raw === name || raw === numStr;
  };
  const taskListHtml = (isLiveMode && Array.isArray(state.gpuDeployLiveSteps) && state.gpuDeployLiveSteps.length > 0
    ? state.gpuDeployLiveSteps.map((s) => s.name)
    : steps)
    .map((label, idx) => {
      const liveStep = isLiveMode && Array.isArray(state.gpuDeployLiveSteps) ? state.gpuDeployLiveSteps[idx] : null;
      const isQuotaRow = liveStep
        ? isLiveStepType(liveStep, 'Quota', 'Quota')
        : (label === '应用 GPU 配额' || label === '移除 GPU 配额');
      const quotaNotice = decision === 'CompletedQuotaNotice' ? state.gpuDeployQuotaNotice : null;
      const isQuotaSkipped = isQuotaRow && quotaNotice?.outcome === 'skipped';
      const isQuotaCaution = isQuotaRow && (quotaNotice?.outcome === 'unconfirmed' || quotaNotice?.outcome === 'unknown');
      const isQuotaFailed = isQuotaRow && quotaNotice?.outcome === 'failed';
      const isSkipped = liveStep
        ? isQuotaSkipped ||
          (isLiveStepType(liveStep, 'Driver', '3') &&
            Boolean(state.gpuDeployLiveSnap?.isDriverSkipped ?? state.gpuDeployLiveSnap?.IsDriverSkipped))
        : (label === driverStepLabel && decision === 'CompletedSkipped') || isQuotaSkipped;
      const isRowError = liveStep
        ? isQuotaFailed || liveStep.status === 'Failed' || liveStep.status === '3'
        : isQuotaFailed ||
          (decision === 'Failed' && idx === (Number.isInteger(state.gpuDeployFailedStepIdx) && state.gpuDeployFailedStepIdx >= 0 ? state.gpuDeployFailedStepIdx : activeIdx));
      const displayLabel = liveStep ? label : t(label);
      const done = liveStep
        ? !isSkipped && !isQuotaCaution && !isRowError && (liveStep.status === 'Success' || liveStep.status === '2')
        : !isSkipped && !isQuotaCaution && !isRowError && (isDone || idx < activeIdx);
      const active = liveStep
        ? liveStep.status === 'Running' || liveStep.status === '1'
        : !isDone && !isRowError && idx === activeIdx;
      const isProgressStep = liveStep
        ? isLiveStepType(liveStep, 'DownloadBundle', '5') || isLiveStepType(liveStep, 'SynthesizeBundle', '6')
        : label === '下载驱动' || label === '合成驱动';
      const showStepProgress = active && isProgressStep && Number.isFinite(state.gpuDeployProgressPct);
      const stepPct = showStepProgress ? Math.max(0, Math.min(100, Math.round(state.gpuDeployProgressPct))) : 0;
      const stepPhaseLabel = liveStep
        ? liveStep.description || `${stepPct}%`
        : label === '下载驱动'
          ? `${stepPct}%`
          : state.gpuDeployProgressPhase === 'verify'
            ? tf('校验部署包 {0}%', stepPct)
            : tf('合成驱动 {0}%', stepPct);
      const iconHtml = isQuotaCaution
        ? '<span class="winui-floating-banner-badge dev-step-badge is-warning" style="width:18px;height:18px;border-radius:9px;font-size:10px;background:var(--SystemFillColorCautionBrush);color:#000;" aria-hidden="true"><span class="fi">&#xF13C;</span></span>'
        : renderDeviceStepIconHtml({ skipped: isSkipped, done, failed: isRowError, active });
      const liveStepDesc = liveStep && liveStep.description ? liveStep.description : '';
      const hideStepDesc = (active && decision === 'FullFallback') || isRowError;
      const rowRightHtml = isSkipped
        ? `<span class="dev-status-muted">${t('已跳过')}</span>`
        : isQuotaCaution
          ? `<span class="dev-status-caution">${quotaNotice?.outcome === 'unknown' ? t('待核实') : t('未确认')}</span>`
          : showStepProgress
            ? `<span class="dev-task-pct">${escapeDeviceHtml(stepPhaseLabel)}</span>`
            : liveStepDesc && !hideStepDesc && (isRowError || active)
              ? `<span class="dev-task-pct">${escapeDeviceHtml(liveStepDesc)}</span>`
              : active && label === inlineActionsStep
                ? inlineActionsHtml
                : '';
      const progressBarHtml = showStepProgress
        ? `<div class="dev-task-progress"><div class="dev-task-progress-fill" style="width:${stepPct}%"></div></div>`
        : '';
      const attachDecisionHere = Boolean(
        decisionBoxHtml &&
          !placedDecisionCard &&
          (liveStep
            ? active &&
              ((isLiveStepType(liveStep, 'Driver', '3') &&
                (decision === 'SelectPartition' || decision === 'FullFallback')) ||
                (isLiveStepType(liveStep, 'SelectBundle', '4') && decision === 'SelectBundle'))
            : label === inlineDecisionTargetStep || t(label) === inlineDecisionTargetStep)
      );
      if (attachDecisionHere) placedDecisionCard = true;
      const inlineHtml = attachDecisionHere ? decisionBoxHtml : '';
      return `
        <div class="dev-task-row ${isRowError ? 'is-error' : active ? 'is-active' : done ? 'is-done' : 'is-pending'}">
          <div class="dev-task-icon">${iconHtml}</div>
          <div style="font-size:14.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);min-width:0;">${escapeDeviceHtml(displayLabel)}</div>
          ${rowRightHtml}
          ${progressBarHtml}
        </div>
        ${inlineHtml}
      `;
    })
    .join('');
  const fallbackDecisionHtml =
    decisionBoxHtml && !placedDecisionCard
      ? `<div class="dev-fallback-decision" id="gpuFallbackDecisionHost">${decisionBoxHtml}</div>`
      : '';

  const hasHeaderAction = Boolean(
    decision === 'PowerOff' ||
      decision === 'FallbackOptions' ||
      decision === 'FullFallback' ||
      decision === 'SelectPartition' ||
      decision === 'SelectBundle' ||
      decision === 'CompletedLinuxMount'
  );
  if (!hasHeaderAction) {
    if (isDone) {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuDecisionDoneBtn" type="button">${t('返回')}</button>`,
        null
      );
    } else {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">${t('返回')}</button>`,
        null
      );
    }
  }

  host.innerHTML = `
    <div class="dev-stack">
      ${completionBoxHtml}
      <div class="dev-task-list">${taskListHtml}</div>
      ${fallbackDecisionHtml}
    </div>
  `;

  const backToList = async () => {
    clearDeployTimer();
    if (isLiveMode && state.gpuLiveSession) {
      const s = state.gpuLiveSession;
      let latestSnap = state.gpuDeployLiveSnap;
      const curState = normalizeGpuDeployState(latestSnap?.state ?? latestSnap?.State);
      try {
        if (curState === 'CleanupRequired') {
          if (typeof s.reconcile === 'function' && hasGpuAllowedAction(latestSnap, 'Reconcile', 5)) {
            latestSnap = await s.reconcile();
            mapLiveGpuSnapshot(latestSnap);
          }
          const hasExplicitActions = Array.isArray(latestSnap?.allowedActions ?? latestSnap?.AllowedActions) &&
            (latestSnap?.allowedActions ?? latestSnap?.AllowedActions).length > 0;
          if (
            typeof s.retryCleanup === 'function' &&
            (hasGpuAllowedAction(latestSnap, 'RetryCleanup', 4) ||
              (!hasExplicitActions && normalizeGpuDeployState(latestSnap?.state ?? latestSnap?.State) === 'CleanupRequired'))
          ) {
            latestSnap = await s.retryCleanup();
            mapLiveGpuSnapshot(latestSnap);
          }
          await ctx.refreshVm?.(vm.id).catch(() => {});
        } else if (!isDone && decision !== 'Failed' && decision !== 'Cancelled') {
          state._gpuSuppressCleanCancel = true;
          try {
            await s.cancel();
          } finally {
            state._gpuSuppressCleanCancel = false;
          }
        }
      } catch (err) {
        showNotice?.(err?.message || t('部分文件未清理完毕'), 'error');
      }
      state.gpuLiveSession = null;
      await s.release().catch(() => {});
    }
    resetLiveDeployState();
    state.gpuMode = 'list';
    renderDashboardSummary();
    rerender();
  };
  const submitLiveDecision = async (kind, payload) => {
    const session = state.gpuLiveSession;
    const pending = state.gpuDeployLiveSnap?.pendingDecision ?? state.gpuDeployLiveSnap?.PendingDecision;
    const reqId = pending?.id ?? pending?.Id;
    if (!session || !reqId) return;
    state.gpuDeployDecision = 'Running';
    rerender();
    try {
      const nextSnap = await session.submitDecision(reqId, kind, payload);
      await finishLiveGpuStep(session, nextSnap);
    } catch (err) {
      state.gpuDeployDecision = 'Failed';
      state.gpuDeployBundleError = err?.message || t('提交 GPU 部署确认失败');
      rerender();
      showNotice?.(state.gpuDeployBundleError, 'error');
    }
  };
  (document.getElementById('gpuBackListFromDeployBtn') || host.querySelector('#gpuBackListFromDeployBtn'))?.addEventListener('click', () => void backToList());
  (document.getElementById('gpuDecisionCancelBtn') || host.querySelector('#gpuDecisionCancelBtn'))?.addEventListener('click', () => void backToList());
  (document.getElementById('gpuDecisionDoneBtn') || host.querySelector('#gpuDecisionDoneBtn'))?.addEventListener('click', () => void backToList());
  (document.getElementById('gpuLinuxFinishBtn') || host.querySelector('#gpuLinuxFinishBtn'))?.addEventListener('click', () => {
    void backToList();
  });
  (document.getElementById('gpuDecisionPowerOffBtn') || host.querySelector('#gpuDecisionPowerOffBtn'))?.addEventListener('click', () => {
    if (isLiveMode && state.gpuLiveSession) {
      void submitLiveDecision('confirmation', { accepted: true });
      return;
    }
    vm.running = false;
    ctx.renderVmList?.();
    renderDashboardSummary();
    state.gpuDeployDecision = 'Running';
    state.gpuDeploySimIdx = (state.gpuDeploySimIdx ?? 1) + 1;
    rerender();
    advanceDeploySimulation();
  });
  const submitLiveBackToPartitions = async () => {
    if (!state.gpuLiveSession) return;
    const pending = state.gpuDeployLiveSnap?.pendingDecision ?? state.gpuDeployLiveSnap?.PendingDecision;
    const reqId = pending?.id ?? pending?.Id;
    if (typeof state.gpuLiveSession.backToPartitions === 'function') {
      state.gpuDeployDecision = 'Running';
      rerender();
      const session = state.gpuLiveSession;
      try {
        const nextSnap = await session.backToPartitions(reqId);
        await finishLiveGpuStep(session, nextSnap);
      } catch (err) {
        state.gpuDeployDecision = 'Failed';
        state.gpuDeployBundleError = err?.message || t('返回分区选择失败');
        rerender();
        showNotice?.(state.gpuDeployBundleError, 'error');
      }
      return;
    }
    await submitLiveDecision('backToPartitions', {});
  };
  (document.getElementById('gpuDecisionReselectPartBtn') || host.querySelector('#gpuDecisionReselectPartBtn'))?.addEventListener('click', () => {
    if (isLiveMode && state.gpuLiveSession) {
      void submitLiveBackToPartitions();
      return;
    }
    clearDeployTimer();
    state.gpuDeployTargetOs = null;
    state.gpuDeployPartitionResolved = false;
    const baseSteps = getDeployStepsForMode(deployMode, null, 'online', isNpuTab);
    state.gpuDeploySimIdx = Math.max(0, baseSteps.indexOf('选择分区'));
    state.gpuDeployDecision = 'SelectPartition';
    rerender();
  });
  (document.getElementById('gpuDecisionSkipDriversBtn') || host.querySelector('#gpuDecisionSkipDriversBtn'))?.addEventListener('click', () => {
    if (isLiveMode && state.gpuLiveSession) {
      void submitLiveDecision('fallback', { action: 'SkipDriver' });
      return;
    }
    clearDeployTimer();
    state.gpuDeployFullFallback = null;
    state.gpuDeployFullSyncAccepted = false;
    state.gpuDeployDecision = 'CompletedSkipped';
    rerender();
  });
  (document.getElementById('gpuDecisionFullSyncBtn') || host.querySelector('#gpuDecisionFullSyncBtn'))?.addEventListener('click', () => {
    if (isLiveMode && state.gpuLiveSession) {
      void submitLiveDecision('fallback', { action: 'FullRepositoryFallback' });
      return;
    }
    clearDeployTimer();
    state.gpuDeployFullFallback = null;
    state.gpuDeployFullSyncAccepted = true;
    state.gpuDeployDecision = 'Running';
    rerender();
    advanceDeploySimulation();
  });
  host.querySelectorAll('[data-gpu-part]').forEach((row) => {
    row.addEventListener('click', (e) => {
      if (e.target.closest('.setting-info-btn, [data-stop-prop]')) return;
      state.gpuSelectedPartitionId = row.getAttribute('data-gpu-part');
      rerender();
    });
  });
  (document.getElementById('gpuDecisionPartNextBtn') || host.querySelector('#gpuDecisionPartNextBtn'))?.addEventListener('click', () => {
    const selectedPart = activePartitions.find((p) => p.id === state.gpuSelectedPartitionId) || activePartitions[0];
    if (isLiveMode && state.gpuLiveSession) {
      if (!selectedPart) return;
      state.gpuSelectedWindowsPartitionId = selectedPart.osType === 'Windows' ? selectedPart.id : null;
      void submitLiveDecision('partition', { partitionId: selectedPart.id });
      return;
    }
    state.gpuDeployPartitionResolved = true;
    if (selectedPart?.osType === 'Linux') {
      state.gpuDeployTargetOs = 'linux';
      state.gpuDeployBundleError = '';
      const linuxSteps = getDeployStepsForMode(deployMode, 'linux', state.gpuLinuxBundleSource || 'online', isNpuTab);
      state.gpuDeploySimIdx = linuxSteps.indexOf('选择部署包');
      state.gpuDeployDecision = 'SelectBundle';
      rerender();
      return;
    }
    state.gpuDeployTargetOs = 'windows';
    const winSteps = getDeployStepsForMode(deployMode, 'windows', 'online', isNpuTab, hasQuotaStep);
    state.gpuDeployDecision = 'Running';
    state.gpuDeploySimIdx = isQuotaOnlyMode
      ? winSteps.length - 1
      : winSteps.indexOf(driverStepLabel);
    rerender();
    advanceDeploySimulation();
  });
  host.querySelectorAll('[data-gpu-bundle-src]').forEach((row) => {
    row.addEventListener('click', () => {
      state.gpuLinuxBundleSource = row.getAttribute('data-gpu-bundle-src') || 'online';
      state.gpuDeployBundleError = '';
      rerender();
    });
  });
  const runLiveBundleInspect = async (rawPath, { updateDomOnly = false } = {}) => {
    const trimmed = String(rawPath || '').trim();
    const seq = (state.gpuBundleInspectSeq || 0) + 1;
    state.gpuBundleInspectSeq = seq;
    const syncUi = (st) => {
      if (updateDomOnly) {
        const nextBtn = document.getElementById('gpuBundleNextBtn') || host.querySelector('#gpuBundleNextBtn');
        const inspectHost = host.querySelector('#gpuBundleInspectHost');
        const isZip = trimmed.length > 0 && /\.zip$/i.test(trimmed);
        if (nextBtn) nextBtn.disabled = !(isZip && st?.status === 'valid');
        if (inspectHost) {
          if (!trimmed || !isZip || st?.status === 'error') {
            inspectHost.innerHTML = '';
          } else if (st?.status === 'checking') {
            inspectHost.innerHTML = renderStorageInlineBannerHtml({ severity: 'info', text: t('正在校验部署包…') });
          } else if (st?.status === 'valid') {
            const archText = st.arch || 'x86_64';
            const verText = st.version || '';
            const kCount = Number.isFinite(Number(st.kernelCount)) ? Number(st.kernelCount) : null;
            const txt = verText && kCount !== null
              ? tf('部署包校验通过（{0}，{1}，含 {2} 个内核模块）', archText, verText, kCount)
              : tf(
                  '部署包校验通过（{0}{1}{2}）',
                  archText,
                  verText ? `，${verText}` : '',
                  kCount !== null ? tf('，含 {0} 个内核模块', kCount) : ''
                );
            inspectHost.innerHTML = renderStorageInlineBannerHtml({ severity: 'success', text: txt });
          } else {
            inspectHost.innerHTML = '';
          }
        }
      } else {
        rerender();
      }
    };
    if (!trimmed) {
      state.gpuLinuxBundleInspect = null;
      syncUi(null);
      return;
    }
    if (!/\.zip$/i.test(trimmed)) {
      state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: t('部署包文件需为 .zip 压缩包') };
      syncUi(state.gpuLinuxBundleInspect);
      showNotice?.(t('部署包文件需为 .zip 压缩包'), 'error');
      return;
    }
    if (typeof ctx.serverAdapter?.inspectLinuxGpuPvBundle !== 'function') {
      state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: t('当前服务端未提供部署包校验接口') };
      syncUi(state.gpuLinuxBundleInspect);
      showNotice?.(state.gpuLinuxBundleInspect.error, 'error');
      return;
    }
    state.gpuLinuxBundleInspect = { status: 'checking', path: trimmed, token: trimmed };
    syncUi(state.gpuLinuxBundleInspect);
    try {
      const insp = await ctx.serverAdapter.inspectLinuxGpuPvBundle(trimmed);
      if (state.gpuBundleInspectSeq !== seq) return;
      if (String(state.gpuLinuxLocalBundlePath || '').trim().toLowerCase() !== trimmed.toLowerCase()) return;
      const arch = insp?.architecture ?? insp?.Architecture ?? '';
      const version = insp?.version ?? insp?.Version ?? '';
      const rawKernelCount = insp?.kernelCount ?? insp?.KernelCount;
      const kernelCount = Number.isFinite(Number(rawKernelCount)) ? Number(rawKernelCount) : undefined;
      const explicitInvalid = insp?.isValid === false || insp?.IsValid === false;
      const ok = Boolean(insp && !explicitInvalid && (insp.isValid === true || insp.IsValid === true || arch || version || kernelCount !== undefined));
      if (ok) {
        state.gpuLinuxBundleInspect = {
          status: 'valid',
          path: trimmed,
          token: trimmed,
          arch: arch || 'x86_64',
          version: version || '',
          kernelCount
        };
        syncUi(state.gpuLinuxBundleInspect);
      } else {
        const errMsg = insp?.error || insp?.Error || t('宿主机部署包校验失败');
        state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: errMsg };
        syncUi(state.gpuLinuxBundleInspect);
        showNotice?.(errMsg, 'error');
      }
    } catch (err) {
      if (state.gpuBundleInspectSeq !== seq) return;
      const errMsg = err?.message || t('宿主机部署包校验失败');
      state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: errMsg };
      syncUi(state.gpuLinuxBundleInspect);
      showNotice?.(errMsg, 'error');
    }
  };
  const localInput = host.querySelector('#gpuBundleLocalPathInput');
  localInput?.addEventListener('input', (e) => {
    const val = e.target.value;
    state.gpuLinuxLocalBundlePath = val;
    state.gpuLinuxLocalFile = null;
    state.gpuLinuxBundleInspect = null;
    state.gpuDeployBundleError = '';
    if (state.gpuBundleInspectTimer) {
      clearTimeout(state.gpuBundleInspectTimer);
      state.gpuBundleInspectTimer = null;
    }
    const trimmed = val.trim();
    const valid = trimmed.length > 0 && /\.zip$/i.test(trimmed);
    const nextBtn = document.getElementById('gpuBundleNextBtn') || host.querySelector('#gpuBundleNextBtn');
    const inspectHost = host.querySelector('#gpuBundleInspectHost');
    if (isLiveMode) {
      if (nextBtn) nextBtn.disabled = true;
      if (inspectHost) inspectHost.innerHTML = '';
      if (!trimmed) return;
      state.gpuBundleInspectTimer = setTimeout(() => {
        state.gpuBundleInspectTimer = null;
        if (state.gpuMode !== 'deploy' || state.gpuDeployDecision !== 'SelectBundle') return;
        void runLiveBundleInspect(trimmed, { updateDomOnly: true });
      }, 350);
      return;
    }
    if (nextBtn) nextBtn.disabled = !valid;
    if (inspectHost) {
      inspectHost.innerHTML =
        trimmed && !valid
          ? renderStorageInlineBannerHtml({ severity: 'error', text: t('部署包文件需为 .zip 压缩包') })
          : '';
    }
  });
  host.querySelector('#gpuBundleBrowseBtn')?.addEventListener('click', () => {
    if (isLiveMode && typeof ctx.openHostFsPicker === 'function') {
      void ctx.openHostFsPicker({
        title: t('选择宿主机上的 Linux GPUPV 部署包 (.zip)'),
        mode: 'file',
        ext: '.zip',
        initialPath: state.gpuLinuxLocalBundlePath || ''
      }).then(async (picked) => {
        if (!picked) return;
        state.gpuLinuxLocalFile = null;
        state.gpuLinuxLocalBundlePath = picked;
        state.gpuDeployBundleError = '';
        if (state.gpuBundleInspectTimer) {
          clearTimeout(state.gpuBundleInspectTimer);
          state.gpuBundleInspectTimer = null;
        }
        await runLiveBundleInspect(picked, { updateDomOnly: false });
      });
      return;
    }
    host.querySelector('#gpuBundleFileInput')?.click();
  });
  host.querySelector('#gpuBundleFileInput')?.addEventListener('change', (e) => {
    const file = e.target.files?.[0];
    if (!file) return;
    const inspectToken = `${file.name}:${file.size}:${file.lastModified}`;
    state.gpuLinuxLocalFile = file;
    state.gpuLinuxLocalBundlePath = file.name;
    state.gpuDeployBundleError = '';
    state.gpuLinuxBundleInspect = { status: 'checking', token: inspectToken };
    rerender();
    inspectLocalLinuxPvBundle(file, getVmExpectedLinuxArch(vm)).then((res) => {
      if (state.gpuLinuxBundleInspect?.token !== inspectToken) return;
      state.gpuLinuxBundleInspect = res.ok
        ? {
            status: 'valid',
            token: inspectToken,
            arch: res.arch,
            version: res.version,
            kernelCount: res.kernelCount
          }
        : { status: 'error', token: inspectToken, error: res.error };
      rerender();
    });
  });
  (document.getElementById('gpuBackPartitionFromBundleBtn') || host.querySelector('#gpuBackPartitionFromBundleBtn'))?.addEventListener('click', () => {
    clearDeployTimer();
    if (isLiveMode && state.gpuLiveSession) {
      if (canGoBackDecision) {
        void submitLiveBackToPartitions();
      } else {
        void backToList();
      }
      return;
    }
    state.gpuDeployTargetOs = null;
    state.gpuDeployPartitionResolved = false;
    state.gpuDeployProgressPct = null;
    state.gpuDeployProgressPhase = null;
    state.gpuDeployBundleError = '';
    const baseSteps = getDeployStepsForMode(deployMode, null, 'online', isNpuTab);
    state.gpuDeploySimIdx = baseSteps.indexOf('选择分区');
    state.gpuDeployDecision = 'SelectPartition';
    rerender();
  });
  (document.getElementById('gpuBundleNextBtn') || host.querySelector('#gpuBundleNextBtn'))?.addEventListener('click', () => {
    const source = state.gpuLinuxBundleSource || 'online';
    if (isLiveMode && state.gpuLiveSession) {
      void submitLiveDecision('linuxBundle', {
        source: source === 'local' ? 'LocalFile' : 'Online',
        localBundlePath: source === 'local' ? (state.gpuLinuxLocalBundlePath || '').trim() : null
      });
      return;
    }
    const linuxSteps = getDeployStepsForMode(deployMode, 'linux', source, isNpuTab);
    const nextStep = source === 'online' ? t('下载驱动') : t('合成驱动');
    state.gpuDeployBundleError = '';
    state.gpuDeployDecision = 'Running';
    state.gpuDeploySimIdx = linuxSteps.indexOf(nextStep);
    state.gpuDeployProgressPct = 0;
    state.gpuDeployProgressPhase = source === 'online' ? 'download' : 'verify';
    rerender();
    advanceDeploySimulation();
  });
  host.querySelector('#gpuDecisionBackPartBtn')?.addEventListener('click', () => {
    state.gpuDeployTargetOs = null;
    state.gpuDeployPartitionResolved = false;
    state.gpuDeployDecision = 'SelectPartition';
    rerender();
  });
  host.querySelector('#gpuDecisionWinInjectBtn')?.addEventListener('click', () => {
    markVmGpuDriversDeployed(state.gpuAssignmentsByVm[vm.id], HOST_GPUS);
    state.gpuDriverMismatch = false;
    state.gpuDeployDecision = 'Completed';
    showNotice(t('已完成 Windows 驱动注入'));
    backToList();
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
  return;
}
