import {
  ST_PARENT_BADGE_GLYPHS,
  escapeDeviceHtml,
  getStopIndex,
  renderEnergySliderTrackHtml,
  renderPivotTrackHtml,
  renderStorageInlineBannerHtml,
  sortPickerByAvailability
} from './shared.js';
import {
  ST_BLOCK_STOPS,
  ST_CAPACITY_STOPS,
  ST_SECTOR_STOPS,
  isNewDiskVhd,
  deriveMatrixFromState,
  formatCapacityEquiv,
  getCapacityStopPos,
  getStorageAddExistingDiskPath,
  getStorageAddNewDiskPath,
  planStorageSlotBatch,
  resolvePhysicalOpticalSelection,
  resolvePhysicalSelection,
  resolveVmStoragePowerState,
  toBinaryStorageUnitText
} from './storage-model.js';
import {
  inspectExistingPathState,
  inspectNewDiskCapState,
  inspectNewDiskPathState,
  inspectNewIsoOutputState,
  renderParentInspectHtml
} from './storage-path-inspection.js';
import { t, tf } from '../i18n.js';

function renderMatrixSourceRowHtml({ matrixDrive, matrixSource, generation }) {
  const isDvd = matrixDrive === 'DvdDrive';
  const labels = isDvd
    ? { existing: t('连接文件'), create: t('新建 ISO'), physical: t('物理光驱') }
    : { existing: t('连接文件'), create: t('新建硬盘'), physical: t('物理磁盘') };
  const physDisabled = isDvd && generation !== 1;
  const physMuted = physDisabled ? 'is-muted' : '';

  return `
    <div class="winui-card-row">
      <div class="setting-row-title">${t('添加方式')}</div>
      <div class="isa-pill-track cols-3 st-source-track" role="tablist">
        <button class="isa-pill-btn ${matrixSource === 'existing' ? 'active' : ''}" data-st-matrix-source="existing" type="button">${labels.existing}</button>
        <button class="isa-pill-btn ${matrixSource === 'create' ? 'active' : ''}" data-st-matrix-source="create" type="button">${labels.create}</button>
        <button class="isa-pill-btn ${matrixSource === 'physical' ? 'active' : ''} ${physMuted}" data-st-matrix-source="physical" type="button" ${physDisabled ? t('disabled title="仅第 1 代虚拟机支持直通物理光驱"') : ''}>${labels.physical}</button>
      </div>
    </div>
  `;
}

export function renderSectorOptions(f, renderSettingLabelHtml) {
  if (isNewDiskVhd(f)) {
    return `<div class="energy-card-head">
      ${renderSettingLabelHtml(t('物理扇区格式'), '')}
      <div class="energy-val-inline"><span class="energy-num-input compact-num is-readonly">${t('默认')}</span></div>
    </div>`;
  }
  const sectorIdx = getStopIndex(ST_SECTOR_STOPS, f.sectorFormat);
  const sectorStop = ST_SECTOR_STOPS[sectorIdx];
  return `
    <div class="energy-card-head">
      ${renderSettingLabelHtml(
        t('物理扇区格式'),
        t('逻辑扇区为来宾寻址单位，物理扇区为底层写入对齐单位：\n默认：不指定扇区参数，采用创建器默认配置。\n512n：逻辑 512 B / 物理 512 B\n512e：逻辑 512 B / 物理 4096 B\n4Kn：逻辑 4096 B / 物理 4096 B')
      )}
      <div class="energy-val-inline">
        <span class="energy-num-input compact-num is-readonly" id="stSectorValText">${escapeDeviceHtml(sectorStop.label)}</span>
      </div>
    </div>
    ${renderEnergySliderTrackHtml({
      id: 'stSectorSlider',
      max: ST_SECTOR_STOPS.length - 1,
      value: sectorIdx,
      ratio: sectorIdx / Math.max(1, ST_SECTOR_STOPS.length - 1),
      tooltipText: sectorStop.tip,
      tooltipId: 'stSectorTooltip'
    })}
  `;
}

export function renderBlockOptions(f, renderSettingLabelHtml) {
  if (isNewDiskVhd(f)) {
    return `<div class="energy-card-head">
      ${renderSettingLabelHtml(t('虚拟块大小'), '')}
      <div class="energy-val-inline"><span class="energy-num-input compact-num is-readonly">${t('默认')}</span></div>
    </div>`;
  }
  const blockIdx = getStopIndex(ST_BLOCK_STOPS, f.blockSize);
  const blockStop = ST_BLOCK_STOPS[blockIdx];
  return `
    <div class="energy-card-head">
      ${renderSettingLabelHtml(
        t('虚拟块大小'),
        t('.vhdx 块分配表（BAT）单个有效载荷块大小：\n默认：不指定块大小参数，采用创建器默认配置。\n块越小，稀疏分配粒度越细。块越大，元数据开销越低。')
      )}
      <div class="energy-val-inline">
        <span class="energy-num-input compact-num is-readonly" id="stBlockNumText">${escapeDeviceHtml(blockStop.num)}</span>
        <span class="energy-num-unit" id="stBlockUnitText" style="${blockStop.unit ? '' : 'display:none;'}">${escapeDeviceHtml(blockStop.unit)}</span>
      </div>
    </div>
    ${renderEnergySliderTrackHtml({
      id: 'stBlockSlider',
      max: ST_BLOCK_STOPS.length - 1,
      value: blockIdx,
      ratio: blockIdx / Math.max(1, ST_BLOCK_STOPS.length - 1),
      tooltipText: blockStop.tip,
      tooltipId: 'stBlockTooltip'
    })}
  `;
}

function renderStorageAddBodyRowsHtml({
  f,
  intent,
  effectiveDriveType,
  generation,
  items,
  HOST_PHYSICAL_DISKS = [],
  HOST_OPTICAL_DRIVES = [],
  headerRowsHtml,
  renderSettingLabelHtml,
  vm = null,
  activeSlot = null,
  running = false,
  isLive = false,
  liveCreateParentChain = null
}) {
  if (intent === 'existing') {
    const isDisk = effectiveDriveType === 'HardDisk';
    const activePath = isDisk ? getStorageAddExistingDiskPath(f) : String(f.isoPath || '');
    const pathState = inspectExistingPathState(f, effectiveDriveType, items);
    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${isDisk ? t('虚拟磁盘文件路径') : t('ISO 映像文件')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stExistingPathInput" value="${escapeDeviceHtml(activePath)}" placeholder="${isDisk ? 'D:\\Hyper-V\\Virtual Hard Disks\\disk.vhdx' : t('D:\\ISO\\system.iso（可留空以添加空光驱）')}" />
            <button class="winui-btn" id="stExistingBrowseBtn" type="button">${t('浏览')}</button>
          </div>
          <div id="stExistingInspectHost">${pathState ? renderStorageInlineBannerHtml(pathState) : ''}</div>
        </div>
      </div>
    `;
  }

  if (intent === 'new-disk') {
    const vhdType = f.vhdType || 'Dynamic';
    const isDiff = vhdType === 'Differencing';
    const curSizeRaw = String(f.sizeGb ?? '128').trim();
    const curSizeNum = Math.max(1, Number.parseInt(curSizeRaw, 10) || 128);
    const capPos = getCapacityStopPos(curSizeNum);
    const capRatio = capPos / Math.max(1, ST_CAPACITY_STOPS.length - 1);
    const capEquiv = formatCapacityEquiv();
    const advOpen = Boolean(f.showAdvancedDiskOptions);
    const savePathState = inspectNewDiskPathState(f, { items, isLive });
    const capNoticeState = inspectNewDiskCapState(f);
    const capNoticeHtml = capNoticeState
      ? renderStorageInlineBannerHtml({
          severity: capNoticeState.severity,
          text: capNoticeState.text,
          actionHtml: capNoticeState.fixVhdx
            ? `<button class="winui-btn st-pinspect-fix-btn" type="button" id="stCapFixVhdxBtn">${t('改存 .vhdx')}</button>`
            : ''
        })
      : '';
    const diskTypeDesc =
      t('动态扩展：按写入块动态分配宿主机空间。\n') +
      t('固定大小：创建时按逻辑容量一次性预分配全部空间。\n') +
      t('差异磁盘：链接只读父盘，仅记录增量写入块。');

    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${t('虚拟磁盘文件路径')}</span>
            <span class="st-field-hint">${t('按文件扩展名区分 .vhd / .vhdx')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stNewDiskPathInput" value="${escapeDeviceHtml(getStorageAddNewDiskPath(f))}" placeholder="D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx" />
            <button class="winui-btn" id="stNewDiskBrowseBtn" type="button">${t('保存到')}</button>
          </div>
          <div id="stNewDiskPathInspectHost">${savePathState ? renderStorageInlineBannerHtml(savePathState) : ''}</div>
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml(t('磁盘类型'), diskTypeDesc)}
          <div class="isa-pill-track cols-3 inline-width" role="tablist">
            <button class="isa-pill-btn ${vhdType === 'Dynamic' ? 'active' : ''}" data-st-vhdtype="Dynamic" type="button">${t('动态扩展')}</button>
            <button class="isa-pill-btn ${vhdType === 'Fixed' ? 'active' : ''}" data-st-vhdtype="Fixed" type="button">${t('固定大小')}</button>
            <button class="isa-pill-btn ${vhdType === 'Differencing' ? 'active' : ''}" data-st-vhdtype="Differencing" type="button">${t('差异磁盘')}</button>
          </div>
        </div>
        ${isDiff
            ? `
              <div class="st-field-stack">
                <div class="st-field-head">
                  <span class="st-field-title">${t('父盘路径')}</span>
                  <span class="st-field-hint">${t('容量与扇区格式自动继承父盘')}</span>
                </div>
                <div class="st-input-group">
                  <input type="text" class="winui-textbox is-mono" id="stParentDiskInput" value="${escapeDeviceHtml(f.parentPath || '')}" placeholder="${t('选择只读父盘文件 (.vhd / .vhdx)')}" />
                  <button class="winui-btn" id="stParentBrowseBtn" type="button">${t('浏览')}</button>
                </div>
                <div id="stParentInspectHost">${renderParentInspectHtml(f, { isLive, liveChain: liveCreateParentChain })}</div>
              </div>
            `
            : `
              <div class="st-slider-block">
                <div class="energy-card-head">
                  ${renderSettingLabelHtml(t('虚拟容量'), t('暴露给虚拟机系统的逻辑容量（GiB），.vhd 上限 2040 GiB，.vhdx 上限 64 TiB'))}
                  <div class="energy-val-inline">
                    <input
                      type="text"
                      class="energy-num-input compact-num"
                      id="stNewDiskSizeInput"
                      value="${escapeDeviceHtml(curSizeRaw)}"
                      style="width:${Math.max(2, curSizeRaw.length + 0.5)}ch;"
                    />
                    <span class="energy-num-unit">GiB</span>
                  </div>
                </div>
                ${renderEnergySliderTrackHtml({
                  id: 'stCapacitySlider',
                  max: ST_CAPACITY_STOPS.length - 1,
                  value: Math.round(capPos),
                  ratio: capRatio,
                  tooltipText: `${curSizeNum} GiB${capEquiv}`,
                  tooltipId: 'stCapacityTooltip'
                })}
                <div id="stNewDiskCapInspectHost">${capNoticeHtml}</div>
              </div>
              <div class="winui-card-row" id="stAdvancedToggleRow" style="cursor:pointer;">
                <div class="setting-row-title">${t('高级格式参数')}</div>
                <span class="fi" style="font-size:12px;color:var(--TextFillColorSecondaryBrush);">${advOpen ? '&#xE70E;' : '&#xE70D;'}</span>
              </div>
              ${advOpen
                  ? `
                    <div class="st-adv-slider-grid">
                      <div class="st-adv-slider-col" id="stSectorColumn">${renderSectorOptions(f, renderSettingLabelHtml)}</div>
                      <div class="st-adv-slider-col" id="stBlockColumn">${renderBlockOptions(f, renderSettingLabelHtml)}
                      </div>
                    </div>
                  `
                  : ''}
            `}
      </div>
    `;
  }

  if (intent === 'new-iso') {
    const isoOutState = inspectNewIsoOutputState(f, { items, isLive });
    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${t('来源目录')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stIsoSourceInput" value="${escapeDeviceHtml(f.isoSourceDir || '')}" placeholder="C:\\Drivers\\Package" />
            <button class="winui-btn" id="stIsoFolderBrowseBtn" type="button">${t('浏览')}</button>
          </div>
        </div>
        <div class="winui-card-row">
          <div class="setting-row-title">${t('卷标')}</div>
          <input type="text" class="winui-textbox" id="stIsoVolumeInput" style="width:240px;" value="${escapeDeviceHtml(f.isoVolumeLabel || '')}" placeholder="NewISO" />
        </div>
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${t('输出路径')}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stIsoOutputInput" value="${escapeDeviceHtml(f.isoOutputPath || '')}" placeholder="D:\\Hyper-V\\ISO\\output.iso" />
            <button class="winui-btn" id="stIsoOutputBrowseBtn" type="button">${t('保存到')}</button>
          </div>
          <div id="stNewIsoInspectHost">${isoOutState ? renderStorageInlineBannerHtml(isoOutState) : ''}</div>
        </div>
      </div>
    `;
  }

  // intent === 'physical' (merged inside the same GroupedCard as headerRowsHtml per WinUI 3 VmStorageSettingsView.Add.cs)
  const safePhysicalDisks = Array.isArray(HOST_PHYSICAL_DISKS) ? HOST_PHYSICAL_DISKS : [];
  const safeOpticalDrives = Array.isArray(HOST_OPTICAL_DRIVES) ? HOST_OPTICAL_DRIVES : [];
  const { attachedDiskNums, selectedSet: selectedDiskSet } = resolvePhysicalSelection(safePhysicalDisks, items, f);
  const showOptical = f.physicalKind === 'optical';
  const { isOpticalAttached, selectedSet: selectedOpticalSet } = resolvePhysicalOpticalSelection(safeOpticalDrives, items, f);

  const sortedPhysicalDisks = sortPickerByAvailability(safePhysicalDisks, (d) => {
    const assignedElsewhere = Boolean(d.ownerVmId && vm?.id && String(d.ownerVmId).toLowerCase() !== String(vm.id).toLowerCase());
    if (d.canPassthrough && !attachedDiskNums.has(d.number) && !assignedElsewhere) return 0;
    return attachedDiskNums.has(d.number) || assignedElsewhere ? 1 : 2;
  });

  const diskPickerHtml =
    sortedPhysicalDisks.length === 0
      ? `<div class="st-phys-empty" style="font-size:13px;color:var(--TextFillColorSecondaryBrush);opacity:0.65;padding:4px 0;">${t('未找到可用物理磁盘')}</div>`
      : sortedPhysicalDisks.map((d) => {
          const alreadyAddedHere = attachedDiskNums.has(d.number) || Boolean(d.ownerVmId && vm?.id && String(d.ownerVmId).toLowerCase() === String(vm.id).toLowerCase());
          const assignedElsewhere = !alreadyAddedHere && Boolean(d.ownerVmId);
          const disabled = !d.canPassthrough || alreadyAddedHere || assignedElsewhere;
          const sel = !disabled && selectedDiskSet.has(d.number);
          const isOnline = d.isOffline === false || String(d.status || '').toLowerCase() === 'online';
          const isOffline = d.isOffline === true || String(d.status || '').toLowerCase() === 'offline';
          const statusText = isOnline ? t('联机') : isOffline ? t('脱机') : (d.status ? t(d.status) : '');
          const reasonText = t(d.unavailabilityReason) || t('当前不可作为直通磁盘');
          const tagHtml = alreadyAddedHere
            ? `<span class="dev-picker-tag">${t('已分配给当前虚拟机')}</span>`
            : assignedElsewhere
              ? `<span class="dev-picker-tag">${t('已分配给其他虚拟机')}</span>`
              : !d.canPassthrough
                ? `<span class="dev-picker-tag-wrap"><span class="dev-picker-tag">${t('不可直通')}</span><button class="setting-info-btn" style="width:20px;height:20px;min-width:20px;min-height:20px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:13.5px;">&#xE946;</span></button></span>`
                : `<span class="dev-picker-tag">${t('可直通')}</span>`;
          const subSpans = [tf('磁盘 {0}', d.number), statusText]
            .filter(Boolean)
            .map((part) => `<span class="dev-b-sub-part">${escapeDeviceHtml(part)}</span>`)
            .join('');
          const tagName = disabled ? 'div' : 'button';
          return `
            <${tagName}
              class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
              ${disabled ? '' : `data-phys-disk="${d.number}" type="button"`}
            >
              <span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>
              <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;"><span class="fi">&#xEC59;</span></div>
              <div style="min-width:0;">
                <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(d.friendlyName)}</div>
                <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                  ${subSpans}
                </div>
              </div>
              <div class="dev-picker-meta-right">
                ${tagHtml}
                <span class="dev-status-muted">${escapeDeviceHtml(toBinaryStorageUnitText(d.sizeText))}</span>
              </div>
            </${tagName}>
          `;
        }).join('');

  const opticalPickerHtml =
    generation !== 1
      ? `
        <div class="winui-floating-banner is-inline is-warning" role="status">
          <span class="winui-floating-banner-badge">${ST_PARENT_BADGE_GLYPHS.warning}</span>
          <div class="st-pinspect-line">
            <span class="st-pinspect-title">${t('第 2 代虚拟机不支持物理光驱直通（仅第 1 代 IDE 支持）')}</span>
          </div>
          <button class="winui-btn st-pinspect-fix-btn" id="stSwitchToVirtualDvdBtn" type="button">${t('改用连接文件')}</button>
        </div>
      `
      : safeOpticalDrives.length === 0
        ? `<div class="st-phys-empty" style="font-size:13px;color:var(--TextFillColorSecondaryBrush);opacity:0.65;padding:4px 0;">${t('未找到可用物理光驱')}</div>`
        : sortPickerByAvailability(safeOpticalDrives, (o) => {
            const added = isOpticalAttached(o);
            const assignedElsewhere = !added && Boolean(o.ownerVmId && vm?.id && String(o.ownerVmId).toLowerCase() !== String(vm.id).toLowerCase());
            const canPass = o.canPassthrough !== false;
            if (!added && !assignedElsewhere && canPass) return 0;
            return added || assignedElsewhere ? 1 : 2;
          }).map((o) => {
            const alreadyAddedHere = isOpticalAttached(o) || Boolean(o.ownerVmId && vm?.id && String(o.ownerVmId).toLowerCase() === String(vm.id).toLowerCase());
            const assignedElsewhere = !alreadyAddedHere && Boolean(o.ownerVmId);
            const canPass = o.canPassthrough !== false;
            const disabled = !canPass || alreadyAddedHere || assignedElsewhere;
            const sel = !disabled && selectedOpticalSet.has(o.id);
            const reasonText = t(o.unavailabilityReason) || t('当前不可作为直通光驱');
            const tagHtml = alreadyAddedHere
              ? `<span class="dev-picker-tag">${t('已分配给当前虚拟机')}</span>`
              : assignedElsewhere
                ? `<span class="dev-picker-tag">${t('已分配给其他虚拟机')}</span>`
                : !canPass
                  ? `<span class="dev-picker-tag-wrap"><span class="dev-picker-tag">${t('不可直通')}</span><button class="setting-info-btn" style="width:20px;height:20px;min-width:20px;min-height:20px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:13.5px;">&#xE946;</span></button></span>`
                  : `<span class="dev-picker-tag">${t('可直通')}</span>`;
            const tagName = disabled ? 'div' : 'button';
            return `
              <${tagName}
                class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
                ${disabled ? '' : `data-phys-optical="${escapeDeviceHtml(o.id)}" type="button"`}
              >
                <span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>
                <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;"><span class="fi">&#xE958;</span></div>
                <div style="min-width:0;">
                  <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(o.model)}</div>
                  ${o.drive ? `<div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;"><span class="dev-b-sub-part">${escapeDeviceHtml(o.drive)}</span></div>` : ''}
                </div>
                <div class="dev-picker-meta-right">
                  ${tagHtml}
                  <span class="dev-status-muted">${escapeDeviceHtml(o.drive || '')}</span>
                </div>
              </${tagName}>
            `;
          }).join('');

  const selectedBatchCount = showOptical
    ? (generation === 1 ? selectedOpticalSet.size : 0)
    : selectedDiskSet.size;
  const plannedBatchSlots = selectedBatchCount > 0
    ? planStorageSlotBatch(selectedBatchCount, {
        f,
        activeSlot,
        generation,
        running,
        driveType: showOptical ? 'DvdDrive' : 'HardDisk',
        items
      })
    : [];
  let batchFeedbackHtml = '';
  if (!(showOptical && generation !== 1) && selectedBatchCount > 0) {
    if (plannedBatchSlots.length < selectedBatchCount) {
      batchFeedbackHtml = `<div style="margin-top:8px;">${renderStorageInlineBannerHtml({
        severity: 'warning',
        text: t('可用插槽不足，请减少所选设备')
      })}</div>`;
    } else if (selectedBatchCount > 1) {
      batchFeedbackHtml = `<div style="margin-top:8px;">${renderStorageInlineBannerHtml({
        severity: 'info',
        text: tf('已选 {0} 项，将从所选插槽起依次挂载', selectedBatchCount)
      })}</div>`;
    }
  }

  const physInnerHtml =
    showOptical && generation !== 1
      ? `<div class="st-field-stack st-phys-group-row">${opticalPickerHtml}</div>`
      : `
        <div class="st-field-stack st-phys-group-row" style="padding:12px 16px;">
          <div class="dev-picker-list">
            ${showOptical ? opticalPickerHtml : diskPickerHtml}
          </div>
          ${batchFeedbackHtml}
        </div>
      `;

  return `
    <div class="winui-card" style="margin-bottom:0;">
      ${headerRowsHtml || ''}
      ${physInnerHtml}
    </div>
  `;
}

export function renderStorageSlotGridHtml({
  slotMeta,
  controllerType,
  controllerNumber,
  location,
  generation = null,
  typeAttr = 'data-st-ctrl-type',
  numberId = 'stCtrlNumberSelect',
  locationId = 'stCtrlLocationSelect',
  disabled = false
}) {
  const supportsScsi = slotMeta.types.includes('SCSI');
  const supportsIde = slotMeta.types.includes('IDE');
  const showIdePill = generation === 1 ? true : generation === 2 ? false : supportsIde;
  const selDisabledAttr = disabled ? 'disabled' : '';

  return `
    <div class="dev-slot-grid">
      <div class="dev-field-col">
        <label class="dev-field-lbl">${t('控制器')}</label>
        <div class="isa-pill-track">
          <button class="isa-pill-btn ${controllerType === 'SCSI' ? 'active' : ''}" ${typeAttr}="SCSI" ${disabled || !supportsScsi ? 'disabled' : ''} type="button">SCSI</button>
          ${showIdePill ? `<button class="isa-pill-btn ${controllerType === 'IDE' ? 'active' : ''}" ${typeAttr}="IDE" ${disabled || !supportsIde ? 'disabled' : ''} type="button">IDE</button>` : ''}
        </div>
      </div>
      <div class="dev-field-col">
        <label class="dev-field-lbl">${t('编号')}</label>
        <select class="winui-select" id="${numberId}" ${selDisabledAttr}>
          ${slotMeta.numbers.map((n) => `<option value="${n}" ${Number(controllerNumber) === n ? 'selected' : ''}>${tf('控制器 {0}', n)}</option>`).join('')}
        </select>
      </div>
      <div class="dev-field-col">
        <label class="dev-field-lbl">${t('位置')}</label>
        <select class="winui-select" id="${locationId}" ${selDisabledAttr}>
          ${slotMeta.locs.length > 0
              ? slotMeta.locs.map((loc) => `<option value="${loc}" ${Number(location) === loc ? 'selected' : ''}>${tf('位置 {0}', loc)}</option>`).join('')
              : `<option value="" disabled selected>${t('无空闲位置')}</option>`}
        </select>
      </div>
    </div>
  `;
}

function renderManualSlotGridHtml({ f, slotMeta, generation = null }) {
  return renderStorageSlotGridHtml({
    slotMeta,
    controllerType: f.controllerType,
    controllerNumber: f.controllerNumber,
    location: f.location,
    generation
  });
}

function renderSlotCardHtml({ f, slotMeta, activeSlot, generation, running, batchCount = 1, renderSettingLabelHtml }) {
  const autoPreview =
    f.autoLocation && activeSlot
      ? batchCount > 1
        ? tf('{0} 控制器 {1}（起始位置 {2}）', activeSlot.controllerType, activeSlot.controllerNumber, activeSlot.location)
        : tf('{0} 控制器 {1}（位置 {2}）', activeSlot.controllerType, activeSlot.controllerNumber, activeSlot.location)
      : '';
  const autoSlotHelp = t('开启后自动分配可用控制器与位置，关闭后可手动指定控制器、编号和插槽位置');

  return `
    <div class="winui-card" id="stAddSlotCard" style="margin-bottom:0;">
      <div class="winui-card-row">
        ${
          typeof renderSettingLabelHtml === 'function'
            ? renderSettingLabelHtml(t('自动选择插槽'), autoSlotHelp)
            : `<div class="setting-row-title">${t('自动选择插槽')}</div>`
        }
        <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
          ${autoPreview ? `<span style="font-size:12.5px;color:var(--TextFillColorSecondaryBrush);">${escapeDeviceHtml(autoPreview)}</span>` : ''}
          <div class="winui-switch ${f.autoLocation ? 'on' : ''}" id="stAutoSlotSwitch" data-custom-switch="true" role="switch" aria-checked="${f.autoLocation}">
            <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
          </div>
        </div>
      </div>
      ${!f.autoLocation ? renderManualSlotGridHtml({ f, slotMeta, generation }) : ''}
    </div>
  `;
}

export function renderStorageAddLayoutHtml({ state, f, intent, effectiveDriveType, slotMeta, activeSlot, generation, running, vm = null, items, HOST_PHYSICAL_DISKS, HOST_OPTICAL_DRIVES, renderSettingLabelHtml, addActionBtnsHtml = '', setPageTabsTrailingAction = null, isLive = false, liveCreateParentChain = null, unresolvedBannerHtml = '' }) {
  const { driveType: matrixDrive, sourceMode: matrixSource } = deriveMatrixFromState(state, f);
  const hideSlotBecauseGen2Optical = intent === 'physical' && f.physicalKind === 'optical' && generation !== 1;
  const gen1RunningDvdBlocked = generation === 1 && running && effectiveDriveType === 'DvdDrive';
  const hideSlotCard = hideSlotBecauseGen2Optical || gen1RunningDvdBlocked;
  const pivotOpts = { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction };

  const topNavHtml = renderPivotTrackHtml(
    `
      <button class="st-pivot-btn ${matrixDrive === 'HardDisk' ? 'active' : ''}" data-st-matrix-drive="HardDisk" type="button" role="tab" aria-selected="${matrixDrive === 'HardDisk'}">
        <span class="fi" style="font-size:15px;">&#xEDA2;</span>
        <span>${t('硬盘')}</span>
      </button>
      <button class="st-pivot-btn ${matrixDrive === 'DvdDrive' ? 'active' : ''}" data-st-matrix-drive="DvdDrive" type="button" role="tab" aria-selected="${matrixDrive === 'DvdDrive'}">
        <span class="fi" style="font-size:15px;">&#xE958;</span>
        <span>${t('光驱')}</span>
      </button>
    `,
    addActionBtnsHtml,
    pivotOpts
  );
  const headerRowsHtml = renderMatrixSourceRowHtml({ matrixDrive, matrixSource, generation });

  const bodyRowsHtml = renderStorageAddBodyRowsHtml({
    f,
    intent,
    effectiveDriveType,
    generation,
    items,
    HOST_PHYSICAL_DISKS,
    HOST_OPTICAL_DRIVES,
    headerRowsHtml,
    renderSettingLabelHtml,
    vm,
    activeSlot,
    running,
    isLive,
    liveCreateParentChain
  });
  const powerState = resolveVmStoragePowerState(vm);
  const isInvalidAddState = powerState !== 'PoweredOff' && powerState !== 'Running';
  const addStateNoticeHtml = isInvalidAddState
    ? renderStorageInlineBannerHtml({
        severity: 'warning',
        text: t('请在虚拟机已关机或正在运行时添加设备')
      })
    : '';
  const gen1RunningDvdNoticeHtml = gen1RunningDvdBlocked
    ? renderStorageInlineBannerHtml({
        severity: 'warning',
        text: t('第 1 代虚拟机运行中不支持热添加光驱，请先关机')
      })
    : '';
  const batchCount =
    intent === 'physical'
      ? f.physicalKind === 'optical'
        ? (f.selectedPhysicalOpticalIds?.length || 0)
        : (f.selectedPhysicalDiskNumbers?.length || 0)
      : 1;

  return `
    <div class="dev-stack">
      ${unresolvedBannerHtml}
      ${topNavHtml}
      ${bodyRowsHtml}
      ${gen1RunningDvdNoticeHtml}
      ${addStateNoticeHtml}
      ${hideSlotCard ? '' : renderSlotCardHtml({ f, slotMeta, activeSlot, generation, running, batchCount, renderSettingLabelHtml })}
    </div>
  `;
}
