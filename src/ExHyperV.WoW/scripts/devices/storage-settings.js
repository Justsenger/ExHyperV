import {
  escapeDeviceHtml,
  formatStorageFileName,
  renderEnergySliderTrackHtml,
  renderPivotTrackHtml,
  renderStorageInlineBannerHtml
} from './shared.js';
import {
  ST_CAPACITY_STOPS,
  cleanStorageMessage,
  ensureStorageSettingsDraft,
  formatCapacityEquiv,
  getCapacityStopPos,
  inspectCreateDiskPathState,
  renderParentInspectHtml,
  renderStorageSlotGridHtml,
  renderUnresolvedStorageBannerHtml
} from './storage-helpers.js';
import {
  computeStorageSettingsApplyState,
  getLiveStorageChainEntry,
  makeEditChainCacheKey,
  resolveStorageDisabledReason,
  wrapDimmedLabelHtml
} from './storage-settings-inspection.js';
import { t, tf } from '../i18n.js';

export { getLiveStorageChainEntry, makeEditChainCacheKey, makeCreateChainCacheKey } from './storage-settings-inspection.js';
export { bindStorageSettingsEvents } from './storage-settings-events.js';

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
  const maintenanceDirty = st.resizeDirty || st.typeDirty || st.parentDirty;
  const mediaEditDisabled = !canWrite || !access.canEditMedia || maintenanceDirty;
  const typeChangeDisabled = !canWrite || !access.canChangeType;
  const upgradeVhdxDisabled = !canWrite || !access.canUpgradeVhdx;

  const resizeNum = Math.max(1, Number.parseInt(String(draft.resizeGb || resizeInsp?.curGb || 128), 10) || 128);
  const capPos = getCapacityStopPos(resizeNum);
  const capRatio = capPos / Math.max(1, ST_CAPACITY_STOPS.length - 1);
  const capEquiv = formatCapacityEquiv();
  const resizeDisabled = !canWrite || Boolean(resizeInsp?.sliderDisabled);
  const resizeSafetyMsg = cleanStorageMessage(liveResizeSafety?.data?.message ?? liveResizeSafety?.data?.Message ?? '');
  const resizeLockReason = !resizeDisabled || !canWrite || access.kind === 'loading'
    ? ''
    : (isLive && !liveResizeSafety?.data && !vmPowerLocked && access.kind === 'none')
      ? t('当前无法取得可调整的容量范围')
      : (resizeSafetyMsg || disabledReason);
  const compactDisabled = !canWrite || !access.canCompact || isFixed || st.hasDirty;
  const deleteFileDisabled = !canWrite || !access.canDeleteFile;

  const compactDescText = isFixed
    ? t('固定大小磁盘不支持压缩体积')
    : access.kind === 'host-mounted' && access.canCompact
      ? t('此磁盘已挂载到宿主机。压缩时会根据文件系统记录，回收未使用的空间。')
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
      ${activeTab === 'disk' && mediaDirty ? renderStorageInlineBannerHtml({severity:'warning', text:t('请先应用磁盘路径更改，再编辑新磁盘。')}) : ''}
      ${activeTab === 'mount' && maintenanceDirty ? renderStorageInlineBannerHtml({severity:'warning', text:t('请先应用磁盘设置，再更换磁盘路径。')}) : ''}
      ${activeTab === 'disk' ? (mediaDirty ? '<div inert style="opacity:0.45">' + diskToolsCardHtml + '</div>' : diskToolsCardHtml) : mountSettingsCardHtml}
    </div>
  `;
}
