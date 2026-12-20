import { parseSliderInteger } from './slider-integer.js';
import { bindSliderKeys } from './slider-keys.js';
import { t, tf } from '../i18n.js';
import { MEMORY_SECTIONS, formatVmSummaryConfigText } from '../ui-design-data.js';
import { getVmFieldCondition } from '../vm-conditions.js';

export function createVmSettingsMemory({ appCtx }) {
  // Tab 2: 内存 (VmMemorySettingsView.cs lines 22-101)
  const fmtMemSliderMiB = (v, maxDec = 1) => {
    const gb = v / 1024;
    if (Number(gb.toFixed(maxDec)) <= 0) return `${v} MiB`;
    const gbText = v % 1024 === 0 ? String(gb) : gb.toFixed(maxDec).replace(/\.?0+$/, '');
    return `${v} MiB (${gbText} GB)`;
  };

  const getHostMemorySliderMaxMiB = () => {
    const rawGb = appCtx.serverAdapter.isLive
      ? Number(appCtx.serverAdapter.state.liveHostSnapshot?.sys?.memoryGb ?? 0)
      : 64;
    if (!Number.isFinite(rawGb) || rawGb <= 0) return 65536;
    const rawMib = Math.floor(rawGb * 1024);
    const aligned = rawMib - (rawMib % 2);
    return Math.max(512, Math.min(1048576, aligned));
  };

  const snapMemoryValue = (raw, meta, sliderMax) => {
    if (meta.lowSnapThreshold && raw <= meta.lowSnapThreshold) return meta.min;
    if (raw >= sliderMax - meta.step * 0.5) return sliderMax;
    const snapped = Math.round(raw / meta.step) * meta.step;
    return Math.max(meta.min, Math.min(sliderMax, snapped));
  };

  const MEM_SLIDER_META = {
    Startup: { min: 32, max: 65536, maxTyped: 0, useHostMax: true, lowSnapThreshold: 80, step: 128, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    Weight: {
      min: 0,
      max: 10000,
      maxTyped: 10000,
      step: 100,
      unit: '',
      fmt: (v) => {
        if (v === 5000) return t('紧缺时均分内存（标准）');
        const mult = v / 5000;
        const multStr = mult < 1 ? mult.toFixed(2).replace(/\.?0+$/, '') : mult.toFixed(1).replace(/\.0$/, '');
        return v < 5000 ? tf('紧缺时少分内存（{0}x）', multStr) : tf('紧缺时多抢内存（{0}x）', multStr);
      }
    },
    Minimum: { min: 32, max: 65536, maxTyped: 0, useHostMax: true, lowSnapThreshold: 80, step: 128, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    Maximum: { min: 32, max: 131072, maxTyped: 0, useHostMax: true, lowSnapThreshold: 144, step: 256, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    Buffer: { min: 5, max: 2000, maxTyped: 2000, step: 5, unit: '%', fmt: (v) => `${v}%` },
    LowSizeMiB: { min: 128, max: 3584, maxTyped: 3584, step: 128, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 2) },
    HighSizeMiB: { min: 512, max: 262656, maxTyped: 0, step: 512, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    HighBaseMiB: { min: 4096, max: 262144, maxTyped: 1073741824, step: 1024, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    MaxMemoryBlocksPerNumaNode: { min: 32, max: 262144, maxTyped: 0, useHostMax: true, lowSnapThreshold: 512, step: 1024, unit: 'MiB', fmt: (v) => fmtMemSliderMiB(v, 1) },
    SgxSize: { min: 2, max: 4096, maxTyped: 1048576, step: 2, unit: 'MiB', fmt: (v) => v >= 1024 ? fmtMemSliderMiB(v, 1) : `${v} MiB` }
  };

  const resolveMemSliderMax = (fid) => {
    const meta = MEM_SLIDER_META[fid];
    if (!meta) return 65536;
    return meta.useHostMax ? getHostMemorySliderMaxMiB() : meta.max;
  };

  function renderMemorySection(host, sec) {
    sec.fields.forEach((f) => {
      if (f.savedValue === undefined) f.savedValue = f.value;
    });
    const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);
    const reducingMaximum = () => {
      const maximum = appCtx.getMemoryField('Maximum');
      return isMemoryCompute && memVmNotOff && memVmOffOrRunning && dynEnabled &&
        Number(maximum?.value) < Number(maximum?.savedValue);
    };
    const awaitingAlignment = () => !!host.querySelector('[data-confirm-alignment]:not(:checked)');
    const syncSecActionBtns = () => {
      const dirty = isSecDirty();
      const activeVmId = appCtx.getVm()?.id;
      const saving = Boolean(activeVmId && appCtx.state._memSavingByVm?.[activeVmId]);
      const rev = /** @type {HTMLButtonElement | null} */ (document.getElementById('memGroupRevertBtn'));
      const app = /** @type {HTMLButtonElement | null} */ (document.getElementById('memGroupApplyBtn'));
      const invalid = !!host.querySelector('[data-mem-slider-input][aria-invalid="true"]');
      if (rev) rev.disabled = (!dirty && !invalid) || saving;
      const decreasing = reducingMaximum();
      if (app) app.disabled = !dirty || saving || invalid || decreasing || awaitingAlignment();
      const warning = host.querySelector('[data-maximum-warning]');
      if (warning) warning.hidden = !decreasing;
    };

    const isMemoryCompute = sec.titleEnShort === 'Memory';
    const dynEnabled = Boolean(appCtx.getMemoryField('DynamicMemoryEnabled')?.value);
    const DYN_DEP_IDS = new Set(['Minimum', 'Maximum', 'Buffer']);
    const layoutMode = appCtx.state.memComputeLayoutMode || '2-1-3';
    const dynOffMode = appCtx.state.memDynamicOffMode || 'disable';

    const curMemVm = appCtx.getVm();
    const curMemStates = curMemVm?.id ? appCtx.state.memStatesByVm?.[curMemVm.id] : null;
    const curMemDetail = curMemVm?.id ? appCtx.serverAdapter.state.vmDetailsByVm?.[curMemVm.id] : null;
    const memVmOff = appCtx.isVmPoweredOff(curMemVm);
    const memVmNotOff = !memVmOff;
    const memVmOffOrRunning = appCtx.isVmPoweredOffOrRunning(curMemVm);
    const memIsGen1 = Number(curMemVm?.generation ?? curMemVm?.gen ?? 2) === 1;
    const hostArchLower = appCtx.resolveHostArchLower();
    const cpuModelText = String(
      appCtx.serverAdapter.isLive
        ? (appCtx.serverAdapter.state.liveHostSnapshot?.sys?.cpu || appCtx.state.hostCpuModel || '')
        : (appCtx.state.hostCpuModel || '')
    ).toLowerCase();
    const isHostNonIntel = hostArchLower.includes('arm') || (cpuModelText.length > 0 && !cpuModelText.includes('intel'));
    const sgxEnabledActive = Boolean(
      curMemDetail?.memRaw?.SgxEnabled ??
      curMemDetail?.memRaw?.sgxEnabled ??
      appCtx.getMemoryField('SgxEnabled')?.savedValue ??
      appCtx.getMemoryField('SgxEnabled')?.value
    );
    const SGX_SUB_IDS = new Set(['SgxLaunchControlMode', 'SgxSize', 'SgxLaunchControlDefault']);
    const supportsBackingPageSize = curMemDetail?.memRaw?.SupportsBackingPageSize ?? curMemDetail?.memRaw?.supportsBackingPageSize;
    const hasAssignedDeviceOrGpu = Boolean(
      curMemDetail?.memRaw?.HasAssignedDeviceOrGpu ??
      curMemDetail?.memRaw?.hasAssignedDeviceOrGpu
    );
    const isMemSaving = Boolean(curMemVm?.id && appCtx.state._memSavingByVm?.[curMemVm.id]);
    const renderMemCard = (f, idx, forceNoSpan = false) => {
      const obs = appCtx.resolveObservationDisabled(curMemStates, f.id);
      const isSgxSubField = sec.titleEnShort === 'Security' && SGX_SUB_IDS.has(f.id);
      const isSgxToggle = sec.titleEnShort === 'Security' && f.id === 'SgxEnabled';
      const isSgxHostLocked = isHostNonIntel && (isSgxSubField || (isSgxToggle && !sgxEnabledActive));
      const isMmioLocked = sec.titleEnShort === 'MMIO' && memVmNotOff;
      let isRuntimeLocked = false;
      let runtimeReason = '';
      if (isMemoryCompute) {
        if (f.id === 'Weight') {
          if (!memVmOffOrRunning) {
            isRuntimeLocked = true;
            runtimeReason = t('虚拟机处于关机或运行状态时才能修改此项');
          }
        } else if (f.id === 'Startup') {
          if (dynEnabled || memIsGen1) {
            if (memVmNotOff) {
              isRuntimeLocked = true;
              runtimeReason = t('需要先关闭虚拟机');
            }
          } else if (!memVmOffOrRunning) {
            isRuntimeLocked = true;
            runtimeReason = t('虚拟机处于关机或运行状态时才能修改此项');
          }
        } else if (DYN_DEP_IDS.has(f.id)) {
          if (f.id === 'Minimum' && dynEnabled && hasAssignedDeviceOrGpu) {
            isRuntimeLocked = true;
            runtimeReason = t('已分配直通设备或 GPU 分区，最小内存须等于启动内存');
          } else if (dynEnabled && !memVmOffOrRunning) {
            isRuntimeLocked = true;
            runtimeReason = t('虚拟机处于关机或运行状态时才能修改此项');
          }
        } else if (memVmNotOff) {
          isRuntimeLocked = true;
          runtimeReason = t('需要先关闭虚拟机');
        }
      } else if (memVmNotOff) {
        isRuntimeLocked = true;
        runtimeReason = t('需要先关闭虚拟机');
      }
      const isTrackingDisabled = sec.titleEnShort === 'Extensions' && f.id === 'MemoryAccessTrackingPolicy' && appCtx.getMemoryField('MemoryAccessTrackingState')?.value === '0';
      const isSgxDisabled = isSgxSubField && !appCtx.getMemoryField('SgxEnabled')?.value;
      const isPhysicalBackingDisabled = sec.titleEnShort === 'Mapping'
        && ['EnableColdHint', 'EnableHotHint', 'EnableEpf', 'EnablePrivateCompressionStore'].includes(f.id)
        && appCtx.getMemoryField('BackingType')?.value === '0';
      const isDynDepDisabled = isMemoryCompute && DYN_DEP_IDS.has(f.id) && !dynEnabled;
      const memFieldKey = sec.titleEnShort === 'MMIO' ? 'Mmio.Settings' : `Memory.${f.id}`;
      const localMemBlocked = Boolean(obs) || isSgxHostLocked || isMmioLocked || isRuntimeLocked;
      const localMemReason = obs
        ? obs.reason
        : isSgxHostLocked
          ? t('当前宿主机不支持 SGX（仅支持 Intel 处理器）')
          : isMmioLocked
            ? t('需要先关闭虚拟机')
            : isRuntimeLocked
              ? runtimeReason
              : '';
      const memCond = getVmFieldCondition(curMemVm, curMemDetail, memFieldKey, () => ({
        canModify: !localMemBlocked,
        isHardUnsupported: obs?.tone === 'hard' || isSgxHostLocked,
        reason: localMemReason
      }));
      const condBlocked = !memCond.canModify;
      const isDynDisabled = condBlocked || isDynDepDisabled || isTrackingDisabled || isSgxDisabled || isPhysicalBackingDisabled || isMemSaving;
      const disTone = condBlocked ? (memCond.isHardUnsupported ? 'hard' : 'action') : 'action';
      const disReason = condBlocked
        ? (memCond.source === 'server' && memCond.reason ? memCond.reason : (memCond.reason || localMemReason))
        : isTrackingDisabled
          ? t('需要先启用“内存访问跟踪”')
          : isSgxDisabled
            ? t('需要先启用“SGX”')
            : isPhysicalBackingDisabled
              ? t('需要先改用“虚拟后备”内存')
              : isDynDepDisabled
                ? t('需要先开启“动态内存”')
                : '';
      const labelHtml = appCtx.renderSettingLabelHtml(t(f.title), t(f.desc), disReason, disTone);
      const disClass = isDynDisabled ? 'is-disabled' : '';
      const disTitle = disReason ? `title="${appCtx.escapeHtmlText(disReason)}"` : '';
      if (f.kind === 'choice') {
        const optsList = f.id === 'BackingPageSize' && supportsBackingPageSize === false
          ? f.options.filter(([v]) => v !== '0')
          : f.options;
        const colClass = optsList.length >= 4 ? 'cols-4' : optsList.length === 3 ? 'cols-3' : '';
        const maxVisualPx = Math.max(
          ...optsList.map(([, text]) =>
            [...t(text)].reduce((sum, ch) => sum + (/[\u4e00-\u9fff\u3000-\u303f\uff00-\uffef]/.test(ch) ? 14 : 8), 0)
          )
        );
        const trackWidth = f.trackWidth || (optsList.length >= 4
          ? Math.max(388, (maxVisualPx + 22) * optsList.length)
          : Math.max(340, (maxVisualPx + 22) * 3));
        const pills = optsList
          .map(([val, text]) => {
            const optDis = isDynDisabled || f.disabledOptions?.includes(val);
            const optTitle = isTrackingDisabled ? t('需先启用访问跟踪') : isSgxDisabled ? t('需先启用 SGX') : f.disabledOptions?.includes(val) ? t('该选项暂不可手动选择') : '';
            return `<button type="button" class="isa-pill-btn ${val === f.value ? 'active' : ''}" data-mem-pill-id="${f.id}" data-mem-pill-val="${val}" ${optDis ? `disabled title="${optTitle}"` : ''}>${t(text)}</button>`;
          })
          .join('');
        return `
          <div class="isa-card uniform-1row ${f.noSpan2 ? '' : 'span-2'} ${disClass}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <div class="isa-pill-track ${colClass}" style="width:${trackWidth}px;flex-shrink:0;">
                ${pills}
              </div>
            </div>
          </div>
        `;
      }
      if (f.kind === 'string') {
        return `
          <div class="isa-card uniform-1row ${f.span2 && !forceNoSpan ? 'span-2' : ''} ${disClass}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <input type="text" class="winui-textbox" data-mem-string-id="${appCtx.escapeHtmlText(f.id)}" style="width:310px;height:32px;flex-shrink:0;" value="${appCtx.escapeHtmlText(f.value || '')}" placeholder="${appCtx.escapeHtmlText(t(f.placeholder || ''))}" ${isDynDisabled ? 'disabled' : ''} />
            </div>
          </div>
        `;
      }
      if (f.kind === 'toggle') {
        const spanClass = (isMemoryCompute || f.span2) && !forceNoSpan ? 'span-2' : '';
        return `
          <div class="isa-card uniform-1row ${spanClass} ${disClass}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <div class="winui-switch ${f.value ? 'on' : ''}${isDynDisabled ? ' disabled' : ''}" data-custom-switch="true" data-mem-field-id="${f.id}" ${isDynDisabled ? 'data-mem-disabled="1"' : ''}>
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
          </div>
        `;
      }
      const meta = MEM_SLIDER_META[f.id];
      if (meta) {
        const sliderMax = resolveMemSliderMax(f.id);
        const parsedRaw = parseInt(String(f.value ?? '').trim(), 10);
        const baseVal = Number.isFinite(parsedRaw) ? parsedRaw : meta.min;
        const numVal = meta.maxTyped > 0 ? Math.max(meta.min, Math.min(meta.maxTyped, baseVal)) : Math.max(meta.min, baseVal);
        const ratio = Math.max(0, Math.min(1, (numVal - meta.min) / Math.max(1, sliderMax - meta.min)));
        const isDirty = f.value !== f.savedValue;
        const unitStr = f.unit ?? meta.unit ?? '';
        const spanClass = f.span2 && !forceNoSpan ? 'span-2' : '';
        return `
          <div class="energy-card compact-head-mode ${spanClass} ${isDirty ? 'is-dirty' : ''} ${disClass}" data-mem-slider-card="${f.id}" ${disTitle}>
            <div class="energy-card-head">
              ${labelHtml}
              <div class="energy-val-group">
                <div class="energy-val-inline">
                  <input
                    type="text"
                    class="energy-num-input compact-num"
                    data-mem-slider-input="${f.id}"
                    value="${numVal}"
                    style="width:${Math.max(2.2, String(numVal).length + 1.1)}ch;"
                    ${isDynDisabled ? 'disabled' : ''}
                  />
                  ${unitStr ? `<span class="energy-num-unit">${unitStr}</span>` : ''}
                </div>
              </div>
            </div>
            <div
              class="winui-energy-slider mode-fader thumb-slim-bar ${isDynDisabled ? 'is-disabled' : ''}"
              data-mem-slider="${f.id}"
              style="--energy-ratio:${ratio.toFixed(4)};"
              role="slider"
              aria-valuemin="${meta.min}"
              aria-valuemax="${sliderMax}"
              aria-valuenow="${numVal}"
              tabindex="${isDynDisabled ? '-1' : '0'}"
            >
              <div class="winui-energy-tooltip" data-mem-tooltip="${f.id}">${meta.fmt(numVal)}</div>
              <div class="winui-energy-track">
                <div class="winui-energy-fill">
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                  <span class="energy-bubble"></span>
                </div>
                <div class="winui-energy-cells-overlay"></div>
              </div>
              <div class="winui-energy-thumb">
                <span class="thumb-grip"></span>
              </div>
            </div>
          </div>
        `;
      }
      return `
        <div class="isa-card uniform-1row ${disClass}" data-mem-stepper-idx="${idx}" ${disTitle}>
          <div class="isa-card-row">
            ${labelHtml}
            <div class="isa-num-box">
              <button type="button" class="isa-num-step" data-step-dir="-1" title="${t('减小')}" ${isDynDisabled ? 'disabled' : ''}>
                <span class="fi" style="font-size:12px;">&#xE738;</span>
              </button>
              <input type="text" class="isa-num-input" value="${appCtx.escapeHtmlText(f.value)}" ${isDynDisabled ? 'disabled' : ''} />
              <button type="button" class="isa-num-step" data-step-dir="1" title="${t('增大')}" ${isDynDisabled ? 'disabled' : ''}>
                <span class="fi" style="font-size:12px;">&#xE710;</span>
              </button>
            </div>
          </div>
        </div>
      `;
    };

    const page = sec.fields.find(f => f.id === 'BackingPageSize');
    const changes = [];
    if (String(page?.value) === '2' && String(page?.savedValue) !== '2') {
      const saved = id => {
        const field = appCtx.getMemoryField(id);
        return field?.savedValue ?? field?.value;
      };
      const startup = Math.ceil(Number(saved('Startup')) / 1024) * 1024;
      for (const id of ['Startup', 'Minimum', 'Maximum', 'MaxMemoryBlocksPerNumaNode']) {
        const before = Number(saved(id));
        if (!Number.isFinite(before)) continue;
        const after = id === 'MaxMemoryBlocksPerNumaNode'
          ? Math.max(1024, Math.floor(before / 1024) * 1024)
          : saved('DynamicMemoryEnabled') ? Math.ceil(before / 1024) * 1024 : startup;
        if (before !== after) changes.push(t(appCtx.getMemoryField(id).title) + ' ' + before + ' → ' + after + ' MiB');
      }
    }
    let bodyGridHtml = '';
    if (isMemoryCompute && layoutMode === '2-1-3') {
      const byId = Object.fromEntries(sec.fields.map((f, i) => [f.id, { f, i }]));
      const order = dynEnabled || dynOffMode !== 'hide'
        ? ['Startup', 'Weight', 'DynamicMemoryEnabled', 'Minimum', 'Maximum', 'Buffer']
        : ['Startup', 'Weight', 'DynamicMemoryEnabled'];
      bodyGridHtml = `<div class="isa-grid-2x2">${order
        .filter((id) => byId[id])
        .map((id) => renderMemCard(byId[id].f, byId[id].i))
        .join('')}</div>`;
    } else if (isMemoryCompute && layoutMode === '2x3') {
      const byId = Object.fromEntries(sec.fields.map((f, i) => [f.id, { f, i }]));
      const order = dynEnabled || dynOffMode !== 'hide'
        ? ['Startup', 'DynamicMemoryEnabled', 'Minimum', 'Maximum', 'Buffer', 'Weight']
        : ['Startup', 'DynamicMemoryEnabled', 'Weight'];
      bodyGridHtml = `<div class="isa-grid-2x2">${order
        .filter((id) => byId[id])
        .map((id) => renderMemCard(byId[id].f, byId[id].i, true))
        .join('')}</div>`;
    } else {
      bodyGridHtml = `<div class="isa-grid-2x2">${sec.fields.map((f, idx) => renderMemCard(f, idx)).join('')}</div>`;
    }

    const sgxInfoBannerHtml = isHostNonIntel && sgxEnabledActive
      ? `<div class="winui-floating-banner is-inline is-info" role="status" style="margin-bottom:4px;"><span class="winui-floating-banner-badge is-info"><span class="fi">&#xE946;</span></span><span>${appCtx.escapeHtmlText(t('当前宿主机不支持 SGX，建议在“机密计算”中将其关闭，关闭后将禁止再次开启'))}</span></div>`
      : '';

    host.innerHTML = `
      <div class="proc-group-stack">
        ${sgxInfoBannerHtml}
        ${bodyGridHtml}
        ${changes.length ? `<label class="winui-floating-banner is-inline is-warning"><input type="checkbox" data-confirm-alignment /> <span>${appCtx.escapeHtmlText(t('确认调整') + ' · ' + changes.join(' · '))}</span></label>` : ''}
        ${isMemoryCompute ? `<div class="winui-floating-banner is-inline is-warning" data-maximum-warning role="status" hidden><span class="winui-floating-banner-text">${t('运行时只能调高最大内存。请先关机再调低。')}</span></div>` : ''}
      </div>
    `;
    appCtx.setPageTabsTrailingAction(
      `<button class="winui-btn" id="memGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="memGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('应用')}</button>`,
      null
    );

    syncSecActionBtns();
    host.querySelector('[data-confirm-alignment]')?.addEventListener('change', syncSecActionBtns);
    host.querySelectorAll('[data-mem-pill-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        const fid = btn.getAttribute('data-mem-pill-id');
        const field = appCtx.getMemoryField(fid);
        if (!field) return;
        field.value = btn.getAttribute('data-mem-pill-val');
        if (fid === 'BackingType') {
          if (field.value === '0') {
            ['EnableColdHint', 'EnableHotHint', 'EnableEpf', 'EnablePrivateCompressionStore'].forEach((id) => {
              const dep = appCtx.getMemoryField(id);
              if (dep) dep.value = false;
            });
          } else if (field.value === '1') {
            const pageField = appCtx.getMemoryField('BackingPageSize');
            if (pageField && pageField.value === '2') {
              pageField.value = '1';
              appCtx.showNotice(t('虚拟后备不支持 1 GB 巨页，已切换为 2 MB 大页'), 'info');
            }
          }
          renderMemorySection(host, sec);
          appCtx.bindSettingsHostControls(host);
          return;
        }
        if (fid === 'BackingPageSize') {
          if (field.value === '2') {
            const backingField = appCtx.getMemoryField('BackingType');
            if (backingField && backingField.value !== '0') {
              backingField.value = '0';
              ['EnableColdHint', 'EnableHotHint', 'EnableEpf', 'EnablePrivateCompressionStore'].forEach((id) => {
                const dep = appCtx.getMemoryField(id);
                if (dep) dep.value = false;
              });
              appCtx.showNotice(t('已为 1 GB 巨页切换到物理后备'), 'info');
            }
          }
          renderMemorySection(host, sec);
          appCtx.bindSettingsHostControls(host);
          return;
        }
        if (fid === 'MemoryAccessTrackingState') {
          renderMemorySection(host, sec);
          appCtx.bindSettingsHostControls(host);
          return;
        }
        const track = btn.closest('.isa-pill-track');
        track?.querySelectorAll('.isa-pill-btn').forEach((p) => p.classList.toggle('active', p === btn));
        syncSecActionBtns();
      });
    });

    host.querySelectorAll('[data-mem-field-id]').forEach((sw) => {
      sw.addEventListener('click', () => {
        if (sw.getAttribute('data-mem-disabled') === '1') return;
        const fid = sw.getAttribute('data-mem-field-id');
        const field = appCtx.getMemoryField(fid);
        if (!field) return;
        field.value = !Boolean(field.value);
        if (fid === 'SgxEnabled' && field.value) {
          const sgxSize = appCtx.getMemoryField('SgxSize');
          if (sgxSize && (parseInt(sgxSize.value || '0', 10) || 0) < 2) {
            sgxSize.value = '2';
          }
        }
        if (fid === 'DynamicMemoryEnabled' || fid === 'SgxEnabled') {
          renderMemorySection(host, sec);
          appCtx.bindSettingsHostControls(host);
          return;
        }
        sw.classList.toggle('on', field.value);
        syncSecActionBtns();
      });
    });

    host.querySelectorAll('[data-mem-string-id]').forEach((inp) => {
      const fid = inp.getAttribute('data-mem-string-id');
      inp.addEventListener('input', () => {
        const field = appCtx.getMemoryField(fid);
        if (!field) return;
        field.value = inp.value;
        syncSecActionBtns();
      });
    });

    host.querySelectorAll('[data-mem-stepper-idx]').forEach((card) => {
      const idx = Number(card.getAttribute('data-mem-stepper-idx'));
      const field = sec.fields[idx];
      const input = card.querySelector('.isa-num-input');
      if (!field || !input) return;
      input.addEventListener('input', () => {
        field.value = input.value;
        syncSecActionBtns();
      });
      card.querySelectorAll('[data-step-dir]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const dir = Number(btn.getAttribute('data-step-dir'));
          const cur = parseInt(input.value || '0', 10) || 0;
          const next = Math.max(field.min ?? 0, cur + dir * (field.step ?? 1));
          input.value = String(next);
          field.value = String(next);
          syncSecActionBtns();
        });
      });
    });

    const updateMemSliderVisual = (fid, rawVal, syncInput = true) => {
      const field = appCtx.getMemoryField(fid);
      const meta = MEM_SLIDER_META[fid];
      if (!field || !meta) return;
      const sliderMax = resolveMemSliderMax(fid);
      const parsed = parseInt(String(rawVal ?? '').trim(), 10);
      const safeNum = Number.isFinite(parsed) ? parsed : meta.min;
      const clamped = meta.maxTyped > 0
        ? Math.max(meta.min, Math.min(meta.maxTyped, safeNum))
        : Math.max(meta.min, safeNum);
      field.value = String(clamped);
      const ratio = Math.max(0, Math.min(1, (clamped - meta.min) / Math.max(1, sliderMax - meta.min)));
      const sliderEl = host.querySelector(`[data-mem-slider="${fid}"]`);
      if (sliderEl) {
        sliderEl.style.setProperty('--energy-ratio', ratio.toFixed(4));
        sliderEl.setAttribute('aria-valuenow', String(clamped));
        sliderEl.setAttribute('aria-valuemax', String(sliderMax));
      }
      const tipEl = host.querySelector(`[data-mem-tooltip="${fid}"]`);
      if (tipEl) tipEl.textContent = meta.fmt(clamped);
      if (syncInput) {
        const inpEl = host.querySelector(`[data-mem-slider-input="${fid}"]`);
        if (inpEl) {
          inpEl.removeAttribute('aria-invalid');
          inpEl.setCustomValidity('');
          inpEl.style.color = '';
          inpEl.value = String(clamped);
          inpEl.style.width = `${Math.max(2.2, String(clamped).length + 1.1)}ch`;
        }
      }
      const cardEl = host.querySelector(`[data-mem-slider-card="${fid}"]`);
      if (cardEl) cardEl.classList.toggle('is-dirty', field.value !== field.savedValue);
      syncSecActionBtns();
    };

    host.querySelectorAll('[data-mem-slider]').forEach((sliderEl) => {
      const fid = sliderEl.getAttribute('data-mem-slider');
      const meta = MEM_SLIDER_META[fid];
      if (!meta) return;
      const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
      let dragging = false;
      let grabOffsetPx = 0;

      const updateFromClientX = (clientX) => {
        const rect = sliderEl.getBoundingClientRect();
        const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
        const usableW = Math.max(1, rect.width - thumbW);
        const x = clientX - rect.left - grabOffsetPx;
        const r = Math.max(0, Math.min(1, x / usableW));
        const sliderMax = resolveMemSliderMax(fid);
        const raw = meta.min + r * (sliderMax - meta.min);
        const snapped = snapMemoryValue(raw, meta, sliderMax);
        updateMemSliderVisual(fid, snapped, true);
      };

      bindSliderKeys(sliderEl, value => updateMemSliderVisual(fid, value, true), meta.step);
      sliderEl.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || sliderEl.classList.contains('is-disabled')) return;
        e.preventDefault();
        sliderEl.focus({ preventScroll: true });
        dragging = true;
        sliderEl.classList.add('is-dragging');
        const thumbRect = thumbEl?.getBoundingClientRect();
        if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
          grabOffsetPx = e.clientX - thumbRect.left;
        } else {
          grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
          updateFromClientX(e.clientX);
        }
        sliderEl.setPointerCapture(e.pointerId);
      });
      sliderEl.addEventListener('pointermove', (e) => {
        if (!dragging) return;
        updateFromClientX(e.clientX);
      });
      const endDrag = (e) => {
        if (!dragging) return;
        dragging = false;
        sliderEl.classList.remove('is-dragging');
        try {
          sliderEl.releasePointerCapture(e.pointerId);
        } catch {}
      };
      sliderEl.addEventListener('pointerup', endDrag);
      sliderEl.addEventListener('pointercancel', endDrag);
    });

    host.querySelectorAll('[data-mem-slider-input]').forEach((inp) => {
      const fid = inp.getAttribute('data-mem-slider-input');
      inp.addEventListener('input', () => {
        inp.style.width = `${Math.max(2.2, (inp.value || '0').length + 1.1)}ch`;
        const parsed = parseSliderInteger(inp.value, MEM_SLIDER_META[fid]?.maxTyped);
        const invalid = parsed === null;
        inp.setAttribute('aria-invalid', String(invalid));
        inp.setCustomValidity(invalid ? t('请输入有效范围内的整数。') : '');
        inp.style.color = invalid ? '#ec674c' : '';
        if (invalid) {
          syncSecActionBtns();
          return;
        }
        updateMemSliderVisual(fid, parsed, false);
      });
      inp.addEventListener('change', () => {
        const parsed = parseSliderInteger(inp.value, MEM_SLIDER_META[fid]?.maxTyped);
        if (parsed !== null) updateMemSliderVisual(fid, parsed, true);
      });
    });

    document.getElementById('memGroupRevertBtn')?.addEventListener('click', () => {
      sec.fields.forEach((f) => {
        f.value = f.savedValue;
      });
      renderMemorySection(host, sec);
      appCtx.bindSettingsHostControls(host);
    });
    document.getElementById('memGroupApplyBtn')?.addEventListener('click', () => {
      if (reducingMaximum() || awaitingAlignment()) return;
      if (host.querySelector('[data-mem-slider-input][aria-invalid="true"]')) return;
      if (isMemoryCompute) {
        const startupVal = parseInt(appCtx.getMemoryField('Startup')?.value || '0', 10) || 0;
        const weightVal = parseInt(appCtx.getMemoryField('Weight')?.value || '0', 10) || 0;
        const minF = appCtx.getMemoryField('Minimum');
        const maxF = appCtx.getMemoryField('Maximum');
        const bufF = appCtx.getMemoryField('Buffer');
        const minVal = parseInt(minF?.value || '0', 10) || 0;
        const maxVal = parseInt(maxF?.value || '0', 10) || 0;
        const bufVal = parseInt(bufF?.value || '0', 10) || 0;
        const dynOn = Boolean(appCtx.getMemoryField('DynamicMemoryEnabled')?.value);
        if (startupVal <= 0) {
          appCtx.showNotice(t('启动内存必须大于 0 MiB'), 'warning');
          return;
        }
        if ((dynOn || (minF && minF.value !== minF.savedValue)) && minVal <= 0) {
          appCtx.showNotice(t('最小内存必须大于 0 MiB'), 'warning');
          return;
        }
        if ((dynOn || (maxF && maxF.value !== maxF.savedValue)) && maxVal <= 0) {
          appCtx.showNotice(t('最大内存必须大于 0 MiB'), 'warning');
          return;
        }
        if (weightVal < 0 || weightVal > 10000) {
          appCtx.showNotice(t('内存权重须为 0 至 10000'), 'warning');
          return;
        }
        if ((dynOn || (bufF && bufF.value !== bufF.savedValue)) && (bufVal < 5 || bufVal > 2000)) {
          appCtx.showNotice(t('内存缓冲比例须为 5% 至 2000%'), 'warning');
          return;
        }
        if (dynOn) {
          const effectiveMinVal = hasAssignedDeviceOrGpu ? startupVal : minVal;
          if (effectiveMinVal > maxVal) {
            appCtx.showNotice(tf('最小内存（{0} MiB）不能超过最大内存（{1} MiB）', effectiveMinVal, maxVal), 'warning');
            return;
          }
          if (effectiveMinVal > startupVal) {
            appCtx.showNotice(tf('最小内存（{0} MiB）不能超过启动内存（{1} MiB）', effectiveMinVal, startupVal), 'warning');
            return;
          }
          if (startupVal > maxVal) {
            appCtx.showNotice(tf('启动内存（{0} MiB）不能超过最大内存（{1} MiB）', startupVal, maxVal), 'warning');
            return;
          }
        }
      }
      const curVm = appCtx.getVm();
      const changedKeys = [];
      const vals = {};
      sec.fields.forEach((f) => {
        if (f.value !== f.savedValue) {
          changedKeys.push(f.id);
          if (f.kind === 'toggle') vals[f.id] = Boolean(f.value);
          else if (f.kind === 'text') vals[f.id] = f.value === '' || f.value == null ? 0 : Number(f.value);
          else if (f.kind === 'choice') vals[f.id] = /^\d+$/.test(String(f.value)) ? Number(f.value) : f.value;
          else vals[f.id] = String(f.value || '');
        }
      });
      if (appCtx.serverAdapter.isLive && curVm && !curVm._empty && changedKeys.length > 0) {
        const targetVmId = curVm.id;
        const savingMap = (appCtx.state._memSavingByVm ||= {});
        if (savingMap[targetVmId]) return;
        savingMap[targetVmId] = true;
        syncSecActionBtns();
        const submittedMap = Object.fromEntries(sec.fields.map((f) => [f.id, f.value]));
        const endWrite = appCtx.beginVmWrite?.(targetVmId);
        const savePromise = sec.titleEnShort === 'MMIO' && typeof appCtx.serverAdapter.saveMmioSetting === 'function'
          ? (async () => {
              for (const k of changedKeys) {
                await appCtx.serverAdapter.saveMmioSetting(targetVmId, k, vals[k]);
              }
            })()
          : appCtx.serverAdapter.saveMemorySettings(targetVmId, vals, changedKeys);
        Promise.resolve(savePromise)
          .then(() => {
            const targetMemMap = appCtx.ensureMemoryStateForVm?.(curVm);
            if (targetMemMap) {
              for (const [fid, fval] of Object.entries(submittedMap)) {
                targetMemMap[fid] = { value: fval, savedValue: fval };
              }
            }
            const stillViewingVm = appCtx.getVm()?.id === targetVmId;
            if (stillViewingVm) {
              sec.fields.forEach((f) => {
                if (f.id in submittedMap) {
                  f.value = submittedMap[f.id];
                  f.savedValue = submittedMap[f.id];
                }
              });
            }
            if (typeof vals.Startup === 'number' && vals.Startup > 0) {
              curVm.memoryGb = Math.max(0.1, Math.round((vals.Startup / 1024) * 10) / 10);
              curVm.configText = formatVmSummaryConfigText(curVm);
              appCtx.renderVmList();
              appCtx.renderDashboardSummary();
            }
            if (stillViewingVm && appCtx.state.navTarget === 'vm' && appCtx.state.activeTabKey === 'memory') {
              host.querySelectorAll('.energy-card.is-dirty').forEach((el) => el.classList.remove('is-dirty'));
            }
            appCtx.showNotice(t('已应用'));
          })
          .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存内存配置失败') }))
          .finally(() => {
            delete savingMap[targetVmId];
            endWrite?.();
            if (appCtx.getVm()?.id === targetVmId && appCtx.state.navTarget === 'vm' && appCtx.state.activeTabKey === 'memory') {
              syncSecActionBtns();
            }
          });
        return;
      }
      sec.fields.forEach((f) => {
        f.savedValue = f.value;
      });
      appCtx.saveMemorySectionFieldsToVm(curVm);
      if (curVm && !curVm._empty && sec === MEMORY_SECTIONS[0]) {
        const startupMib = Number(appCtx.getMemoryField('Startup')?.savedValue || 0);
        if (startupMib > 0) {
          curVm.memoryGb = Math.max(0.1, Math.round((startupMib / 1024) * 10) / 10);
          curVm.usedMemoryGb = Math.min(curVm.usedMemoryGb || 0, curVm.memoryGb);
          curVm.configText = formatVmSummaryConfigText(curVm);
          appCtx.renderVmList();
          appCtx.renderDashboardSummary();
        }
      }
      host.querySelectorAll('.energy-card.is-dirty').forEach((el) => el.classList.remove('is-dirty'));
      syncSecActionBtns();
      appCtx.showNotice(t('已应用'));
    });
  }

  return { renderMemorySection };
}
