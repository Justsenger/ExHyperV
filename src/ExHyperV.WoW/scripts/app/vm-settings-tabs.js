/* VM memory, boot, console, power, security, and compatibility settings tabs. */
import { t, tf, tk } from '../i18n.js';
import { INITIAL_VTPM_BY_VM, MEMORY_SECTIONS, formatVmSummaryConfigText } from '../ui-design-data.js';
import { isVmRunningState } from '../vm-state.js';
import { getVmFieldCondition } from '../vm-conditions.js';
import { renderSchemaToggleCardsHtml, resolveSchemaFieldCondition } from '../ui-schema-renderer.js';

export function createVmSettingsTabs(appCtx) {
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
    const syncSecActionBtns = () => {
      const dirty = isSecDirty();
      const activeVmId = appCtx.getVm()?.id;
      const saving = Boolean(activeVmId && appCtx.state._memSavingByVm?.[activeVmId]);
      const rev = document.getElementById('memGroupRevertBtn');
      const app = document.getElementById('memGroupApplyBtn');
      if (rev) rev.disabled = !dirty || saving;
      if (app) app.disabled = !dirty || saving;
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
            runtimeReason = t('仅在虚拟机已关机或正在运行时可修改此项');
          }
        } else if (f.id === 'Startup') {
          if (dynEnabled || memIsGen1) {
            if (memVmNotOff) {
              isRuntimeLocked = true;
              runtimeReason = t('需要先关闭虚拟机');
            }
          } else if (!memVmOffOrRunning) {
            isRuntimeLocked = true;
            runtimeReason = t('仅在虚拟机已关机或正在运行时可修改此项');
          }
        } else if (DYN_DEP_IDS.has(f.id)) {
          if (dynEnabled && !memVmOffOrRunning) {
            isRuntimeLocked = true;
            runtimeReason = t('仅在虚拟机已关机或正在运行时可修改此项');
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
      </div>
    `;
    appCtx.setPageTabsTrailingAction(
      `<button class="winui-btn" id="memGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="memGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('应用')}</button>`,
      null
    );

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
              appCtx.showNotice(t('虚拟后备不支持 1 GB 巨页，已同步切换为 2 MB 大页'), 'info');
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
              appCtx.showNotice(t('1 GB 巨页需使用物理后备，已同步切换内存后备方式'), 'info');
              renderMemorySection(host, sec);
              appCtx.bindSettingsHostControls(host);
              return;
            }
          }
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

      sliderEl.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || sliderEl.classList.contains('is-disabled')) return;
        e.preventDefault();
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
        const parsed = parseInt(inp.value.trim(), 10);
        if (!Number.isNaN(parsed)) {
          updateMemSliderVisual(fid, parsed, false);
        }
      });
      inp.addEventListener('change', () => {
        const parsed = parseInt(inp.value.trim(), 10);
        updateMemSliderVisual(fid, Number.isNaN(parsed) ? MEM_SLIDER_META[fid]?.min : parsed, true);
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
          appCtx.showNotice(t('启动内存必须大于 0 MiB'), 'error');
          return;
        }
        if ((dynOn || (minF && minF.value !== minF.savedValue)) && minVal <= 0) {
          appCtx.showNotice(t('最小内存必须大于 0 MiB'), 'error');
          return;
        }
        if ((dynOn || (maxF && maxF.value !== maxF.savedValue)) && maxVal <= 0) {
          appCtx.showNotice(t('最大内存必须大于 0 MiB'), 'error');
          return;
        }
        if (weightVal < 0 || weightVal > 10000) {
          appCtx.showNotice(t('内存权重必须在 0 到 10000 之间'), 'error');
          return;
        }
        if ((dynOn || (bufF && bufF.value !== bufF.savedValue)) && (bufVal < 5 || bufVal > 2000)) {
          appCtx.showNotice(t('内存缓冲比例必须在 5% 到 2000% 之间'), 'error');
          return;
        }
        if (dynOn) {
          if (minVal > maxVal) {
            appCtx.showNotice(tf('最小内存（{0} MiB）不能大于最大内存（{1} MiB）', minVal, maxVal), 'error');
            return;
          }
          if (minVal > startupVal) {
            appCtx.showNotice(tf('最小内存（{0} MiB）不能大于启动内存（{1} MiB）', minVal, startupVal), 'error');
            return;
          }
          if (startupVal > maxVal) {
            appCtx.showNotice(tf('启动内存（{0} MiB）不能大于最大内存（{1} MiB）', startupVal, maxVal), 'error');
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

  // 高级 -> 引导顺序 (纯启动设备排序，单击设为首选 + 按住拖拽微调)
  function renderBootTab(host) {
    const flipReorder = (mutateFn) => {
      const before = new Map();
      host.querySelectorAll('[data-boot-id]').forEach((el) => {
        const r = el.getBoundingClientRect();
        before.set(el.dataset.bootId, { x: r.left, y: r.top });
      });

      mutateFn();
      renderBootTab(host);

      host.querySelectorAll('[data-boot-id]').forEach((el) => {
        const old = before.get(el.dataset.bootId);
        if (!old) return;
        const r = el.getBoundingClientRect();
        const dx = old.x - r.left;
        const dy = old.y - r.top;
        if (Math.abs(dx) > 0.5 || Math.abs(dy) > 0.5) {
          el.style.transition = 'none';
          el.style.transform = `translate(${dx}px, ${dy}px)`;
          el.getBoundingClientRect();
          el.style.transition = 'transform 280ms cubic-bezier(0.2, 0.85, 0.25, 1)';
          el.style.transform = '';
        }
      });
    };

    const vm = appCtx.getVm();
    const targetVmId = vm && !vm._empty ? vm.id : '';
    const persistBootOrder = (prevEntries) => {
      if (targetVmId) {
        appCtx.state.bootEntriesByVm[targetVmId] = structuredClone(appCtx.state.bootEntries);
      }
      if (!appCtx.serverAdapter.isLive || !targetVmId) {
        appCtx.showNotice(t('已应用'));
        return;
      }
      const savingMap = (appCtx.state._bootSavingByVm ||= {});
      if (savingMap[targetVmId]) return;
      savingMap[targetVmId] = true;
      const nextEntries = structuredClone(appCtx.state.bootEntries);
      const endWrite = appCtx.beginVmWrite?.(targetVmId);
      const isStillOnBootTab = () =>
        appCtx.getVm()?.id === targetVmId &&
        appCtx.state.navTarget === 'vm' &&
        appCtx.state.activeTabKey === 'advanced' &&
        appCtx.state.advancedSubKey === 'boot';
      Promise.resolve()
        .then(() => appCtx.serverAdapter.saveVmBootOrder(targetVmId, nextEntries))
        .then(() => appCtx.showNotice(t('已应用')))
        .catch((err) => {
          appCtx.state.bootEntriesByVm[targetVmId] = structuredClone(prevEntries);
          if (appCtx.getVm()?.id === targetVmId) {
            appCtx.state.bootEntries = structuredClone(prevEntries);
          }
          if (isStillOnBootTab()) renderBootTab(host);
          appCtx.showNotice(err, 'error', { fallback: t('保存启动顺序失败') });
        })
        .finally(() => {
          delete savingMap[targetVmId];
          endWrite?.();
        });
    };

    if (!Array.isArray(appCtx.state.bootEntries) || appCtx.state.bootEntries.length === 0) {
      host.innerHTML = '<div class="boot-cascade-list"></div>';
      return;
    }

    const isGen1Boot = vm?.generation === 1 || vm?.gen === 1;
    const bootDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const bootCond = getVmFieldCondition(vm, bootDetail, 'Boot.BootOrder', () => ({
      canModify: isGen1Boot ? appCtx.isVmPoweredOff(vm) : appCtx.isVmPoweredOffOrRunning(vm),
      reason: isGen1Boot ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可修改此项')
    }));
    const bootLocked = !bootCond.canModify;
    const bootLockTitle = (bootCond.source === 'server' && bootCond.reason) ? bootCond.reason : (bootCond.reason || (isGen1Boot ? t('需要先关闭虚拟机') : t('仅在虚拟机已关机或正在运行时可修改此项')));
    const itemsHtml = appCtx.state.bootEntries
      .map((b, idx) => {
        const isFirst = idx === 0;

        return `
          <div class="boot-cascade-row" data-boot-row="${idx}">
            <div class="boot-order-item${isFirst ? ' is-primary' : ''}${bootLocked ? ' is-locked' : ''}" data-boot-id="${appCtx.escapeHtmlText(b.id)}" data-boot-idx="${idx}" ${bootLocked ? `title="${appCtx.escapeHtmlText(bootLockTitle)}"` : ''}>
              <span class="fi boot-order-icon">${b.glyph}</span>
              <div class="boot-order-text">
                <span class="boot-order-name">${appCtx.escapeHtmlText(t(b.name))}</span>
                <span class="boot-order-desc">${appCtx.escapeHtmlText(t(b.description))}</span>
              </div>
              <span class="fi boot-order-handle" aria-hidden="true">&#xE700;</span>
            </div>
          </div>
        `;
      })
      .join('');

    host.innerHTML = `
      <div class="boot-cascade-list">
        <div class="boot-order-group">${itemsHtml}</div>
      </div>
    `;

    if (bootLocked) return;

    host.querySelectorAll('[data-boot-idx]').forEach((card) => {
      const startIdx = Number(card.getAttribute('data-boot-idx'));
      card.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || (targetVmId && appCtx.state._bootSavingByVm?.[targetVmId])) return;

        const startY = e.clientY;
        let dragging = false;
        let currentIdx = startIdx;
        const rows = Array.from(host.querySelectorAll('[data-boot-row]'));
        const rects = rows.map((r) => r.getBoundingClientRect());
        const stride = rects.length > 1 ? rects[1].top - rects[0].top : rects[0].height + 10;
        const minDy = -startIdx * stride;
        const maxDy = (appCtx.state.bootEntries.length - 1 - startIdx) * stride;

        const onMove = (ev) => {
          if (ev.pointerId !== e.pointerId) return;
          const rawDy = ev.clientY - startY;
          if (!dragging && Math.abs(rawDy) < 5) return;

          if (!dragging) {
            dragging = true;
            card.setPointerCapture(e.pointerId);
            card.classList.add('is-dragging');
            card.style.transition = 'none';
          }

          const dy = Math.max(minDy, Math.min(maxDy, rawDy));
          card.style.transform = `translateY(${dy}px) scale(1.012)`;
          const targetIdx = Math.max(0, Math.min(appCtx.state.bootEntries.length - 1, startIdx + Math.round(dy / stride)));

          if (targetIdx !== currentIdx) {
            currentIdx = targetIdx;
            rows.forEach((row, i) => {
              if (i === startIdx) return;
              let shift = 0;
              if (startIdx < currentIdx && i > startIdx && i <= currentIdx) shift = -stride;
              else if (startIdx > currentIdx && i >= currentIdx && i < startIdx) shift = stride;
              const inner = row.querySelector('[data-boot-id]');
              if (inner) {
                inner.style.transition = 'transform 200ms cubic-bezier(0.2, 0.85, 0.25, 1)';
                inner.style.transform = shift ? `translateY(${shift}px)` : '';
              }
            });
          }
        };

        const detachPointerListeners = () => {
          window.removeEventListener('pointermove', onMove);
          window.removeEventListener('pointerup', onUp);
          window.removeEventListener('pointercancel', onCancel);
        };

        const onUp = (ev) => {
          if (ev.pointerId !== e.pointerId) return;
          detachPointerListeners();

          if (!dragging) {
            if (startIdx > 0) {
              const prevEntries = structuredClone(appCtx.state.bootEntries);
              flipReorder(() => {
                const [moved] = appCtx.state.bootEntries.splice(startIdx, 1);
                appCtx.state.bootEntries.unshift(moved);
              });
              persistBootOrder(prevEntries);
            }
            return;
          }

          card.classList.remove('is-dragging');
          if (currentIdx !== startIdx) {
            const prevEntries = structuredClone(appCtx.state.bootEntries);
            flipReorder(() => {
              const [moved] = appCtx.state.bootEntries.splice(startIdx, 1);
              appCtx.state.bootEntries.splice(currentIdx, 0, moved);
            });
            persistBootOrder(prevEntries);
          } else {
            card.style.transition = 'transform 180ms cubic-bezier(0.2, 0.85, 0.25, 1)';
            card.style.transform = '';
            rows.forEach((row, i) => {
              if (i !== startIdx) {
                const inner = row.querySelector('[data-boot-id]');
                if (inner) inner.style.transform = '';
              }
            });
          }
        };

        const onCancel = (ev) => {
          if (ev.pointerId !== e.pointerId) return;
          detachPointerListeners();
          if (!dragging) return;

          card.classList.remove('is-dragging');
          card.style.transition = '';
          card.style.transform = '';
          rows.forEach((row, i) => {
            if (i === startIdx) return;
            const inner = row.querySelector('[data-boot-id]');
            if (inner) {
              inner.style.transition = '';
              inner.style.transform = '';
            }
          });
        };

        window.addEventListener('pointermove', onMove);
        window.addEventListener('pointerup', onUp);
        window.addEventListener('pointercancel', onCancel);
      });
    });
  }

  // 控制台 (VmConsoleSupportService + VmDisplaySettingsService)
  function renderConsoleTab(host) {
    if (host._consoleHostClickHandler) {
      host.removeEventListener('click', host._consoleHostClickHandler);
      host._consoleHostClickHandler = null;
    }

    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const secUnavailable = isLive && !isGen1 && !vmDetail?.sec;
    const consoleSupportUnavailable = isLive && (vmDetail?.consoleSupportEnabled === null || vmDetail?.consoleSupportEnabled === undefined);
    const lockOnDisconnectUnavailable = isLive && (vmDetail?.lockOnDisconnect === null || vmDetail?.lockOnDisconnect === undefined);
    const consoleLockedByShield = !isGen1 && Boolean(appCtx.state.advSettings.shielding);
    const consoleOn = !consoleLockedByShield && !consoleSupportUnavailable && Boolean(appCtx.state.advSettings.consoleSupport);
    const enhancedBlockedReason = isGen1
      ? t('第 1 代虚拟机仅支持基本会话，无法配置增强会话资源')
      : consoleLockedByShield
        ? t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
        : !consoleOn
          ? t('已关闭“启用控制台”，开启控制台后才可使用增强会话')
          : '';
    const enhancedCond = getVmFieldCondition(vm, vmDetail, 'Console.EnhancedClipboard', () => ({
      canModify: !enhancedBlockedReason,
      isHardUnsupported: isGen1,
      reason: enhancedBlockedReason
    }));
    const enhancedLocked = !enhancedCond.canModify;
    const enhancedEffectiveReason = enhancedLocked ? ((enhancedCond.source === 'server' && enhancedCond.reason) ? enhancedCond.reason : (enhancedCond.reason || enhancedBlockedReason)) : '';
    const enhancedTone = enhancedCond.isHardUnsupported ? 'hard' : (isGen1 ? 'hard' : 'action');
    const showExternal = appCtx.state.showExtensionEntries && (appCtx.serverAdapter.state.mode === 'demo' || appCtx.serverAdapter.isLive);
    if (!showExternal && appCtx.state.consoleSubTab === 'external') appCtx.state.consoleSubTab = 'general';
    const consoleSubTab = appCtx.state.consoleSubTab || 'general';
    const resPresets = [
      t('默认'),
      '3840 x 2160',
      '2560 x 1440',
      '1920 x 1200',
      '1920 x 1080',
      '1600 x 900',
      '1366 x 768',
      '1280 x 1024',
      '1280 x 720',
      '1024 x 768',
      '800 x 600'
    ];
    const resItems = resPresets
      .map(
        (r) =>
          `<button type="button" class="winui-combo-item ${t(appCtx.state.advSettings.resolution) === t(r) ? 'is-selected' : ''}" data-console-res-preset="${appCtx.escapeHtmlText(t(r))}" role="option" aria-selected="${t(appCtx.state.advSettings.resolution) === t(r)}"><span>${appCtx.escapeHtmlText(t(r))}</span></button>`
      )
      .join('');

    const vmNotOff = !appCtx.isVmPoweredOff(vm);
    const vmNotOffOrRunning = !appCtx.isVmPoweredOffOrRunning(vm);
    const adv = appCtx.state.advSettings;
    const basicCond = getVmFieldCondition(vm, vmDetail, 'Console.BasicEnabled', () => ({
      available: !consoleSupportUnavailable && !secUnavailable,
      canModify: !(isGen1 || consoleLockedByShield || consoleSupportUnavailable || secUnavailable || vmNotOff),
      isHardUnsupported: isGen1,
      reason: isGen1
        ? t('仅支持第 2 代虚拟机')
        : consoleSupportUnavailable || secUnavailable
          ? t('当前无法读取此设置')
          : consoleLockedByShield
            ? t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
            : vmNotOff
              ? t('需要先关闭虚拟机')
              : ''
    }));
    const consoleToggleLocked = !basicCond.canModify;
    const consoleToggleTone = basicCond.isHardUnsupported ? 'hard' : 'action';
    const lockOnDiscCond = getVmFieldCondition(vm, vmDetail, 'Console.LockOnDisconnect', () => ({
      available: !lockOnDisconnectUnavailable,
      canModify: !(lockOnDisconnectUnavailable || vmNotOffOrRunning),
      reason: lockOnDisconnectUnavailable
        ? t('当前无法读取此设置')
        : vmNotOffOrRunning
          ? t('仅在虚拟机已关机或正在运行时可修改此项')
          : ''
    }));
    const lockOnDisconnectLocked = !lockOnDiscCond.canModify;
    const lockOnDisconnectTone = lockOnDiscCond.isHardUnsupported ? 'hard' : 'action';
    const lockOnDisconnectReason = lockOnDisconnectUnavailable
      ? t('当前无法读取此设置')
      : vmNotOffOrRunning
        ? t('仅在虚拟机已关机或正在运行时可修改此项')
        : '';
    const resUnknown = adv.resolutionKnown === false || (isLive && !vmDetail?.displayResolution);
    const resSaving = Boolean(vm?.id && appCtx.state._resSavingByVm?.[vm.id]);
    const resCond = getVmFieldCondition(vm, vmDetail, 'Console.Resolution', () => ({
      available: !consoleSupportUnavailable && !resUnknown,
      canModify: !(consoleLockedByShield || consoleSupportUnavailable || !consoleOn || resUnknown || vmNotOff),
      reason: consoleSupportUnavailable
        ? t('当前无法读取此设置')
        : consoleLockedByShield
          ? t('已在“安全”中开启受防护模式并锁定关闭控制台，当前无基本会话显示控制器，需先关闭受防护模式并启用控制台')
          : !consoleOn
            ? t('已关闭“启用控制台”，当前无基本会话显示控制器，开启控制台后才可设置默认分辨率')
            : resUnknown
              ? t('当前分辨率策略未知或无法读取，暂不支持修改')
              : vmNotOff
                ? t('需要先关闭虚拟机')
                : ''
    }));
    const resLocked = !resCond.canModify || resSaving;
    const resTone = resCond.isHardUnsupported ? 'hard' : 'action';
    const consoleToggleReason = isGen1
      ? t('仅支持第 2 代虚拟机')
      : consoleSupportUnavailable || secUnavailable
        ? t('当前无法读取此设置')
        : consoleLockedByShield
          ? t('已在“安全”中开启受防护模式并锁定关闭，需先关闭受防护模式才能启用')
          : vmNotOff
            ? t('需要先关闭虚拟机')
            : '';
    const resLockedReason = consoleSupportUnavailable
      ? t('当前无法读取此设置')
      : consoleLockedByShield
        ? t('已在“安全”中开启受防护模式并锁定关闭控制台，当前无基本会话显示控制器，需先关闭受防护模式并启用控制台')
        : !consoleOn
          ? t('已关闭“启用控制台”，当前无基本会话显示控制器，开启控制台后才可设置默认分辨率')
          : resUnknown
            ? t('当前分辨率策略未知或无法读取，暂不支持修改')
            : vmNotOff
              ? t('需要先关闭虚拟机')
              : '';
    const basicBodyHtml = `
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2${consoleToggleLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('启用控制台'),
              t('关闭后会移除虚拟显示与键鼠，基本会话与增强会话将不可用，适合改用 RDP、SSH 或 GPU 直通串流'),
              consoleToggleLocked ? ((basicCond.source === 'server' && basicCond.reason) ? basicCond.reason : (basicCond.reason || consoleToggleReason)) : '',
              consoleToggleTone
            )}
            <div class="winui-switch ${consoleOn ? 'on' : ''}${consoleToggleLocked ? ' disabled is-locked' : ''}" data-setting-key="consoleSupport"${consoleToggleLocked ? ' aria-disabled="true"' : ''}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2${lockOnDisconnectLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('断开时锁屏'),
              t('关闭控制台连接窗口时，自动锁定虚拟机内的系统'),
              lockOnDisconnectLocked ? ((lockOnDiscCond.source === 'server' && lockOnDiscCond.reason) ? lockOnDiscCond.reason : (lockOnDiscCond.reason || lockOnDisconnectReason)) : '',
              lockOnDisconnectTone
            )}
            <div class="winui-switch ${adv.lockOnDisconnect ? 'on' : ''}${lockOnDisconnectLocked ? ' disabled is-locked' : ''}" data-setting-key="lockOnDisconnect"${lockOnDisconnectLocked ? ' aria-disabled="true"' : ''}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2${resLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('默认分辨率'),
              t('控制台使用基本会话时的默认窗口分辨率'),
              !resCond.canModify ? ((resCond.source === 'server' && resCond.reason) ? resCond.reason : (resCond.reason || resLockedReason)) : '',
              resTone
            )}
            <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
              <div class="winui-combo" id="consoleResCombo">
                <div class="console-res-field">
                  <input
                    type="text"
                    class="winui-textbox console-res-input"
                    id="consoleResInput"
                    value="${!consoleOn ? '' : appCtx.escapeHtmlText(t(appCtx.state.advSettings.resolution) || t('默认'))}"
                    placeholder="${!consoleOn ? t('未启用控制台') : t('默认 或 宽 x 高')}"
                    autocomplete="off"
                    ${resLocked ? 'disabled' : ''}
                  />
                  <button
                    type="button"
                    class="winui-btn console-res-preset-btn"
                    id="consoleResPresetBtn"
                    title="${t('选择常用分辨率')}"
                    aria-haspopup="listbox"
                    aria-expanded="false"
                    ${resLocked ? 'disabled' : ''}
                  >
                    <span class="fi winui-combo-chevron" style="font-size:12px;">&#xE70D;</span>
                  </button>
                </div>
                <div class="winui-combo-flyout" id="consoleResFlyout" role="listbox" hidden>${resItems}</div>
              </div>
              <button class="winui-btn accent" id="consoleResApplyBtn" type="button" ${resLocked ? 'disabled' : ''}>${t('应用')}</button>
            </div>
          </div>
        </div>
      </div>
    `;

    const enhancedNoticeHtml = enhancedEffectiveReason
      ? `
        <div class="winui-floating-banner is-inline is-warning" role="status" style="margin-bottom:10px;">
          <span class="winui-floating-banner-badge is-warning"><span class="fi">&#xF13C;</span></span>
          <div class="winui-floating-banner-text">${appCtx.escapeHtmlText(enhancedEffectiveReason)}</div>
        </div>
      `
      : '';

    const enhancedBodyHtml = `
      ${enhancedNoticeHtml}
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2${enhancedLocked ? ' is-disabled' : ''}">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('增强会话剪贴板共享'),
              t('允许在增强会话中与虚拟机同步剪贴板内容，修改将在下次连接或重连增强会话时生效'),
              enhancedEffectiveReason,
              enhancedTone
            )}
            <div class="winui-switch ${appCtx.state.advSettings.consoleClipboard !== false ? 'on' : ''}${enhancedLocked ? ' disabled is-locked' : ''}" data-setting-key="consoleClipboard"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
          </div>
        </div>
      </div>
    `;

    const vmAutoOpen = appCtx.getVmAutoOpenConsole(vm);
    const vmDefaultMode = appCtx.getVmDefaultConsoleMode(vm);
    const showExternalPref = Boolean(appCtx.state.showExtensionEntries || vmDefaultMode === 'External');
    const generalBodyHtml = `
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(
              t('默认控制台会话'),
              t('点击连接或自动打开控制台时默认使用的会话模式')
            )}
            <div class="isa-pill-track ${showExternalPref ? 'cols-3' : ''}" id="consoleDefaultSessionSeg" style="min-width:${showExternalPref ? 288 : 220}px;width:fit-content;max-width:100%;grid-template-columns:repeat(${showExternalPref ? 3 : 2},minmax(max-content,auto));flex-shrink:0;" role="radiogroup" aria-label="${t('默认控制台会话')}">
              <button type="button" class="isa-pill-btn ${vmDefaultMode === 'RdpBasic' ? 'active' : ''}" data-console-val="RdpBasic">${t('基本会话')}</button>
              <button type="button" class="isa-pill-btn ${vmDefaultMode === 'RdpEnhanced' ? 'active' : ''}" data-console-val="RdpEnhanced">${t('增强会话')}</button>
              ${showExternalPref ? `<button type="button" class="isa-pill-btn ${vmDefaultMode === 'External' ? 'active' : ''}" data-console-val="External">${t('极致会话')}</button>` : ''}
            </div>
          </div>
        </div>
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(t('启动虚拟机后自动打开控制台'), '')}
            <div class="winui-switch ${vmAutoOpen ? 'on' : ''}" id="consoleAutoOpenSwitch" data-custom-switch="true" role="switch" aria-label="${t('启动虚拟机后自动打开控制台')}" aria-checked="${vmAutoOpen}" tabindex="0">
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>
      </div>
    `;

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="st-pivot-track" role="tablist" style="margin-bottom:12px;">
          <button
            class="st-pivot-btn ${consoleSubTab === 'general' ? 'active' : ''}"
            data-console-subtab="general"
            id="consoleSubGeneralBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'general'}"
          >
            <span class="fi" style="font-size:15px;">&#xE713;</span>
            <span>${t('通用')}</span>
          </button>
          <button
            class="st-pivot-btn ${consoleSubTab === 'basic' ? 'active' : ''}"
            data-console-subtab="basic"
            id="consoleSubBasicBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'basic'}"
          >
            <span class="fi" style="font-size:15px;">&#xE7F4;</span>
            <span>${t('基本会话')}</span>
          </button>
          <button
            class="st-pivot-btn ${consoleSubTab === 'enhanced' ? 'active' : ''}"
            data-console-subtab="enhanced"
            id="consoleSubEnhancedBtn"
            type="button"
            role="tab"
            aria-selected="${consoleSubTab === 'enhanced'}"
          >
            <span class="fi" style="font-size:15px;">&#xE839;</span>
            <span>${t('增强会话')}</span>
          </button>
          ${showExternal ? `
          <button class="st-pivot-btn ${consoleSubTab === 'external' ? 'active' : ''}" data-console-subtab="external" type="button" role="tab"
            aria-selected="${consoleSubTab === 'external'}">
            <span class="fi" style="font-size:15px;">&#xEC4A;</span>
            <span>${t('极致会话')}</span>
          </button>` : ''}
        </div>
        ${consoleSubTab === 'general' ? generalBodyHtml : consoleSubTab === 'external' ? '<div class="isa-grid-2x2" data-external-display></div>' : consoleSubTab === 'enhanced' ? enhancedBodyHtml : basicBodyHtml}
      </div>
    `;

    host.querySelectorAll('[data-console-subtab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        const nextSub = btn.dataset.consoleSubtab;
        if (appCtx.state.consoleSubTab === nextSub) return;
        appCtx.state.consoleSubTab = nextSub;
        host.scrollTop = 0;
        appCtx.renderSettingsArea();
      });
    });

    if (showExternal && appCtx.serverAdapter.isLive && vm && !vm._empty) {
      const extBtn = host.querySelector('[data-console-subtab="external"]');
      if (extBtn) {
        const token = appCtx.settingsRenderToken;
        const client = appCtx.serverAdapter.client;
        const origin = client.baseUrl;
        const info = client.serverInfo;
        const extBackendId = info?.extensionBackends?.[0] || 'External';
        const readStageCode = (stage) => stage?.rawCode ?? stage?.RawCode ?? stage?.code ?? stage?.Code;
        const isStageReady = (code) => code === 6 || String(code ?? '').toLowerCase() === 'ready';
        const isStageDenied = (code) => code === 3 || String(code ?? '').toLowerCase() === 'accessdenied';
        const isStageIncompatible = (code) => code === 5 || String(code ?? '').toLowerCase() === 'incompatible';
        const evaluateExtAccess = (ext, { requireAuthReady = true, registered = true } = {}) => {
          if (!ext || registered === false) {
            return { enabled: false, reason: t('未检测到可用的极致会话扩展服务') };
          }
          const hostCode = readStageCode(ext.host ?? ext.Host);
          const customReason = String(ext.reason ?? ext.Reason ?? '').trim();
          if (!isStageReady(hostCode)) {
            const reason = isStageDenied(hostCode)
              ? t('当前账户或此虚拟机未获极致会话授权')
              : isStageIncompatible(hostCode)
                ? t('极致会话扩展版本不兼容')
                : (customReason || t('未检测到可用的极致会话扩展服务'));
            return { enabled: false, reason };
          }
          const authCode = readStageCode(ext.authorization ?? ext.Authorization);
          if (isStageDenied(authCode) || (requireAuthReady && authCode !== undefined && authCode !== null && !isStageReady(authCode))) {
            return { enabled: false, reason: customReason || t('当前账户或此虚拟机未获极致会话授权') };
          }
          return { enabled: true, reason: '' };
        };
        const setExtState = (ok, reason = '') => {
          extBtn.disabled = !ok;
          extBtn.style.opacity = ok ? '' : '0.45';
          extBtn.title = ok ? '' : (reason || t('未检测到可用的极致会话扩展服务'));
        };
        const summaryEntry = Array.isArray(info?.extensionSummary)
          ? info.extensionSummary.find((item) => item.backendId === extBackendId || item.backendId === 'External')
          : null;
        if (summaryEntry) {
          const initial = evaluateExtAccess(summaryEntry, {
            requireAuthReady: false,
            registered: summaryEntry.connectorRegistered !== false
          });
          setExtState(initial.enabled, initial.reason);
        } else if (Array.isArray(info?.extensionSummary)) {
          setExtState(false, t('未检测到可用的极致会话扩展服务'));
        }
        const canQueryBackends = typeof client.consoleBackends === 'function'
          && info?.consoleProtocolVersions?.includes(2)
          && info?.authenticationMode !== 'loopback';
        if (canQueryBackends) {
          client.consoleBackends(vm.id)
            .then((directory) => {
              if (token !== appCtx.settingsRenderToken || !extBtn.isConnected || !appCtx.serverAdapter.isLive || client.baseUrl !== origin) return;
              const entry = directory?.backends?.find((item) => item.backendId === extBackendId || item.backendId === 'External');
              if (!entry?.extension) return;
              const checked = evaluateExtAccess(entry.extension, { requireAuthReady: true });
              setExtState(checked.enabled, checked.reason);
            })
            .catch(() => {
              // Preserve extension host-summary state on transient endpoint failures without kicking user back to general.
            });
        }
      }
    }

    if (consoleSubTab === 'general') {
      const autoSwitch = host.querySelector('#consoleAutoOpenSwitch');
      const toggleAutoOpen = () => {
        appCtx.setVmAutoOpenConsole(vm?.id, !appCtx.getVmAutoOpenConsole(vm));
        appCtx.renderSettingsArea();
      };
      autoSwitch?.addEventListener('click', toggleAutoOpen);
      autoSwitch?.addEventListener('keydown', (e) => {
        if (e.key === ' ' || e.key === 'Enter') {
          e.preventDefault();
          toggleAutoOpen();
        }
      });
      host.querySelectorAll('#consoleDefaultSessionSeg [data-console-val]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const nextMode = btn.getAttribute('data-console-val') || 'RdpBasic';
          appCtx.setVmDefaultConsoleMode(vm?.id, nextMode);
          appCtx.renderSettingsArea();
          appCtx.consoleCtrl?.syncVmState?.();
        });
      });
      return;
    }

    if (consoleSubTab === 'external') {
      const grid = host.querySelector('[data-external-display]');
      if (appCtx.serverAdapter.isLive) {
        appCtx.renderExtensionDevice(grid, 'display', appCtx.settingsRenderToken);
        return;
      }
      if (!isVmRunningState(vm)) {
        const notice = document.createElement('div');
        notice.className = 'winui-floating-banner is-inline is-info span-2';
        notice.setAttribute('role', 'status');
        const msg = t('虚拟机运行时可调整极致会话显示与传输设置');
        notice.innerHTML = `<span class="winui-floating-banner-badge is-info"><span class="fi">&#xE946;</span></span><span>${appCtx.escapeHtmlText(msg)}</span>`;
        grid.append(notice);
        return;
      }
      appCtx.state.demoDisplayPreferences ??= new Map();
      const prefs = appCtx.state.demoDisplayPreferences.get(vm.id) ?? { refresh: '60 Hz', transport: 'Auto' };
      appCtx.state.demoDisplayPreferences.set(vm.id, prefs);
      function addChoice(label, key, choices) {
        const card = document.createElement('div');
        card.className = 'isa-card uniform-1row span-2';
        const row = document.createElement('label');
        row.className = 'isa-card-row';
        const title = document.createElement('span');
        title.className = 'setting-label-title';
        title.textContent = label;
        const select = document.createElement('select');
        select.className = 'isa-select';
        for (const [value, text] of choices) select.add(new Option(text, value));
        select.value = prefs[key];
        select.onchange = () => { prefs[key] = select.value; };
        row.append(title, select);
        card.append(row);
        grid.append(card);
      }
      addChoice(t('刷新率'), 'refresh', [['60 Hz', '60 Hz'], ['144 Hz', '144 Hz']]);
      addChoice(t('传输模式'), 'transport', [['Auto', t('自动')], ['CPU', 'CPU'], ['GPU', 'GPU']]);
      return;
    }
    if (consoleSubTab !== 'basic') return;

    const resCombo = host.querySelector('#consoleResCombo');
    const resInput = host.querySelector('#consoleResInput');
    const resPresetBtn = host.querySelector('#consoleResPresetBtn');
    const resFlyout = host.querySelector('#consoleResFlyout');

    const closeResFlyout = () => {
      if (!resFlyout || !resCombo || !resPresetBtn) return;
      resFlyout.hidden = true;
      resCombo.classList.remove('is-open');
      resPresetBtn.setAttribute('aria-expanded', 'false');
    };

    const syncResPresetSelection = (val) => {
      resFlyout?.querySelectorAll('[data-console-res-preset]').forEach((item) => {
        const selected = item.getAttribute('data-console-res-preset') === val;
        item.classList.toggle('is-selected', selected);
        item.setAttribute('aria-selected', String(selected));
      });
    };

    const resApplyBtn = host.querySelector('#consoleResApplyBtn');
    const applyConsoleResolution = () => {
      if (resLocked || !resInput) return;
      const targetVmId = vm && !vm._empty ? vm.id : '';
      const savingMap = (appCtx.state._resSavingByVm ||= {});
      if (targetVmId && savingMap[targetVmId]) return;
      const raw = resInput.value.trim();
      if (!raw) {
        appCtx.showNotice(t('请输入有效分辨率，如 1280 x 720'), 'error');
        return;
      }
      let nextStored = '';
      let nextDisplay = '';
      let payloadVal = '';
      if (raw === '默认' || raw === t('默认')) {
        nextStored = tk('默认');
        nextDisplay = t('默认');
        payloadVal = t('默认');
      } else {
        const parts = raw.split(/[xX×*,\s]+/).filter(Boolean);
        const width = parts.length === 2 && /^\d+$/.test(parts[0]) ? Number(parts[0]) : NaN;
        const height = parts.length === 2 && /^\d+$/.test(parts[1]) ? Number(parts[1]) : NaN;
        if (!Number.isInteger(width) || !Number.isInteger(height)) {
          appCtx.showNotice(t('请输入有效分辨率，如 1280 x 720'), 'error');
          return;
        }
        if (width < 200 || width > 7680 || height < 200 || height > 4320) {
          appCtx.showNotice(t('分辨率超出有效范围（宽 200 至 7680，高 200 至 4320）'), 'error');
          return;
        }
        nextStored = `${width & ~1} x ${height & ~1}`;
        nextDisplay = nextStored;
        payloadVal = nextStored;
      }
      if (appCtx.serverAdapter.isLive && targetVmId) {
        savingMap[targetVmId] = true;
        if (resApplyBtn) resApplyBtn.disabled = true;
        if (resPresetBtn) resPresetBtn.disabled = true;
        resInput.disabled = true;
        const endWrite = appCtx.beginVmWrite?.(targetVmId, 'resolution');
        const isStillOnBasicConsole = () =>
          appCtx.getVm()?.id === targetVmId &&
          appCtx.state.navTarget === 'vm' &&
          appCtx.state.activeTabKey === 'advanced' &&
          appCtx.state.advancedSubKey === 'console' &&
          (appCtx.state.consoleSubTab || 'general') === 'basic';
        Promise.resolve()
          .then(() => appCtx.serverAdapter.saveConsoleSetting(targetVmId, 'resolution', payloadVal))
          .then(() => {
            if (appCtx.state.advSettingsByVm?.[targetVmId]) {
              appCtx.state.advSettingsByVm[targetVmId].resolution = nextStored;
            }
            if (appCtx.getVm()?.id === targetVmId) {
              appCtx.state.advSettings.resolution = nextStored;
            }
            if (isStillOnBasicConsole()) {
              resInput.value = nextDisplay;
              syncResPresetSelection(nextDisplay);
              closeResFlyout();
            }
            appCtx.showNotice(t('已应用'));
          })
          .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存控制台分辨率失败') }))
          .finally(() => {
            delete savingMap[targetVmId];
            endWrite?.();
            if (isStillOnBasicConsole()) {
              if (resApplyBtn) resApplyBtn.disabled = false;
              if (resPresetBtn) resPresetBtn.disabled = false;
              resInput.disabled = false;
            }
          });
        return;
      }
      if (targetVmId && appCtx.state.advSettingsByVm?.[targetVmId]) {
        appCtx.state.advSettingsByVm[targetVmId].resolution = nextStored;
      }
      appCtx.state.advSettings.resolution = nextStored;
      resInput.value = nextDisplay;
      syncResPresetSelection(nextDisplay);
      closeResFlyout();
      appCtx.showNotice(t('已应用'));
    };

    resPresetBtn?.addEventListener('click', (e) => {
      e.stopPropagation();
      if (!resFlyout || !resCombo || !resPresetBtn) return;
      const nextOpen = resFlyout.hidden;
      if (nextOpen) {
        syncResPresetSelection(resInput?.value.trim() || '');
        const btnRect = resPresetBtn.getBoundingClientRect();
        const hostRect = host.getBoundingClientRect();
        resFlyout.classList.toggle('is-up', hostRect.bottom - btnRect.bottom < 220);
        resFlyout.hidden = false;
        resCombo.classList.add('is-open');
        resPresetBtn.setAttribute('aria-expanded', 'true');
      } else {
        closeResFlyout();
      }
    });

    resFlyout?.querySelectorAll('[data-console-res-preset]').forEach((item) => {
      item.addEventListener('click', (e) => {
        e.stopPropagation();
        const val = item.getAttribute('data-console-res-preset') || t('默认');
        if (resInput) {
          resInput.value = val;
          resInput.focus();
        }
        syncResPresetSelection(val);
        closeResFlyout();
      });
    });

    host._consoleHostClickHandler = (e) => {
      if (resFlyout && !resFlyout.hidden && !resCombo?.contains(e.target)) {
        closeResFlyout();
      }
    };
    host.addEventListener('click', host._consoleHostClickHandler);

    resInput?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        applyConsoleResolution();
      } else if (e.key === 'Escape') {
        closeResFlyout();
      }
    });

    host.querySelector('#consoleResApplyBtn')?.addEventListener('click', applyConsoleResolution);
  }

  // 电源 (VmPowerService)
  function renderPowerTab(host) {
    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isNotOff = !appCtx.isVmPoweredOff(vm);
    const isNotOffOrRunning = !appCtx.isVmPoweredOffOrRunning(vm);
    const adv = appCtx.state.advSettings;

    const hibUnavailable = isLive && (!vmDetail || vmDetail.enableHibernation === null || vmDetail.enableHibernation === undefined);
    const hibReason = hibUnavailable
      ? t('当前无法读取此设置')
      : isNotOff
        ? t('需要先关闭虚拟机')
        : '';

    const turnOffUnavailable = isLive && (!vmDetail || vmDetail.turnOffOnGuestRestart === null || vmDetail.turnOffOnGuestRestart === undefined);
    const turnOffReason = turnOffUnavailable
      ? t('当前无法读取此设置')
      : isNotOffOrRunning
        ? t('仅在虚拟机已关机或正在运行时可修改此项')
        : '';

    const batteryAvailField = vmDetail?.battery ? (vmDetail.battery.Available ?? vmDetail.battery.available) : undefined;
    const batteryUnsupported = isLive && vmDetail?.battery != null && batteryAvailField === false;
    const batteryUnavailable = isLive && (!vmDetail || vmDetail.battery == null);
    const batteryReason = batteryUnsupported
      ? t('当前虚拟机不支持电池透传')
      : batteryUnavailable
        ? t('当前无法读取此设置')
        : isNotOff
          ? t('需要先关闭虚拟机')
          : '';

    const cardsHtml = renderSchemaToggleCardsHtml('vm.advanced.power', {
      t,
      renderSettingLabelHtml: appCtx.renderSettingLabelHtml,
      resolveItem(item) {
        if (item.id === 'hibernation') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !hibUnavailable,
            canModify: !(hibUnavailable || isNotOff),
            reason: hibReason
          }));
          return {
            checked: !hibUnavailable && adv.hibernation,
            cond,
            fallbackReason: hibReason
          };
        }
        if (item.id === 'turnOffOnRestart') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !turnOffUnavailable,
            canModify: !(turnOffUnavailable || isNotOffOrRunning),
            reason: turnOffReason
          }));
          return {
            checked: !turnOffUnavailable && adv.turnOffOnRestart,
            cond,
            fallbackReason: turnOffReason
          };
        }
        if (item.id === 'batteryPassthrough') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !batteryUnsupported && !batteryUnavailable,
            canModify: !(batteryUnsupported || batteryUnavailable || isNotOff),
            isHardUnsupported: batteryUnsupported,
            reason: batteryReason
          }));
          return {
            checked: !batteryUnavailable && !batteryUnsupported && adv.batteryPassthrough,
            cond,
            fallbackReason: batteryReason
          };
        }
        return {};
      }
    });

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="isa-grid-2x2">
          ${cardsHtml}
        </div>
      </div>
    `;
  }

  // 高级 -> 安全 (安全启动、状态与迁移加密、受防护模式，全部来自 VmSecurityService)
  function renderSecurityTab(host) {
    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const isRunning = !appCtx.isVmPoweredOff(vm);
    const secUnavailable = isLive && !vmDetail?.sec;
    const secSaving = Boolean(vm?.id && appCtx.state._secSavingByVm?.[vm.id]);
    const adv = appCtx.state.advSettings;
    const localCanEditShield = !isGen1 && !isRunning && !secUnavailable;
    const localCanEditEnc = localCanEditShield && !adv.shielding;
    const shieldCond = getVmFieldCondition(vm, vmDetail, 'Security.Shielding', () => ({
      available: !secUnavailable,
      canModify: localCanEditShield,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持受防护模式') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : ''
    }));
    const encCond = getVmFieldCondition(vm, vmDetail, 'Security.Encryption', () => ({
      available: !secUnavailable,
      canModify: localCanEditEnc,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持状态与迁移加密') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : adv.shielding ? t('已由受防护模式锁定开启') : ''
    }));
    const sbCond = getVmFieldCondition(vm, vmDetail, 'Security.SecureBoot', () => ({
      available: !secUnavailable,
      canModify: localCanEditEnc,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持安全启动') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : adv.shielding ? t('已由受防护模式锁定，需先关闭受防护模式才能更改') : ''
    }));
    const sbTplCond = getVmFieldCondition(vm, vmDetail, 'Security.SecureBootTemplate', () => ({
      available: !secUnavailable,
      canModify: localCanEditEnc,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持安全启动') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : adv.shielding ? t('已由受防护模式锁定，需先关闭受防护模式才能更改') : ''
    }));
    const canEditShield = shieldCond.canModify && !secSaving;
    const canEditEnc = encCond.canModify && !secSaving;
    const detailTpls = vmDetail?.secureBootTemplates ?? null;
    const hostTpls = appCtx.serverAdapter.isLive
      ? (Array.isArray(detailTpls) ? detailTpls : Array.isArray(appCtx.serverAdapter.state.secureBootTemplates) ? appCtx.serverAdapter.state.secureBootTemplates : null)
      : null;
    const noHostTemplates = appCtx.serverAdapter.isLive && Array.isArray(hostTpls) && hostTpls.length === 0;
    const sbBaseLocked = !sbCond.canModify || noHostTemplates || secSaving;
    const sbTemplateLocked = Boolean(adv.secureBoot) && !sbTplCond.canModify;
    const encOn = !isGen1 && Boolean(adv.encryptState);
    const shieldOn = !isGen1 && Boolean(adv.shielding);

    const mapTplDisplay = (rawName, rawId) => {
      const lower = String(rawName || '').toLowerCase();
      const idLower = String(rawId || '').toLowerCase().replace(/[{}]/g, '');
      if (idLower === '1734c6e8-3154-4dda-ba5f-a874cc483422' || lower.includes('microsoft windows') || lower === 'microsoftwindows') {
        return { value: 'Microsoft Windows', label: 'Windows' };
      }
      if (idLower === '272e7447-90a4-4563-a4b9-8e4ab00526ce' || lower.includes('uefi')) {
        return { value: tk('Microsoft UEFI 证书颁发机构'), label: 'UEFI / CA' };
      }
      if (idLower === '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3' || lower.includes('shielded') || lower.includes('open source') || lower.includes('开源')) {
        return { value: tk('受防护的开源 VM'), label: t('受防护的开源 VM') };
      }
      const val = rawId || rawName;
      return { value: val, label: rawName || rawId };
    };
    const sbChoices = [{ value: 'off', label: t('关闭') }];
    if (Array.isArray(hostTpls) && hostTpls.length > 0) {
      hostTpls.forEach((tpl) => {
        const tid = String(tpl?.Id ?? tpl?.id ?? '').trim();
        const tname = String(tpl?.Name ?? tpl?.name ?? tid).trim();
        const mapped = mapTplDisplay(tname, tid);
        if (mapped.value && !sbChoices.some((c) => c.value === mapped.value)) {
          sbChoices.push({ value: mapped.value, label: mapped.label });
        }
      });
    } else if (!noHostTemplates) {
      sbChoices.push(
        { value: 'Microsoft Windows', label: 'Windows' },
        { value: tk('Microsoft UEFI 证书颁发机构'), label: 'UEFI / CA' },
        { value: tk('受防护的开源 VM'), label: t('受防护的开源 VM') }
      );
    }
    const rawCurTplId = String(adv.secureBootTemplateId || '').trim();
    const curTplClean = rawCurTplId.toLowerCase().replace(/[{}]/g, '');
    const isUnknownCustomGuid = Boolean(
      !isGen1 && adv.secureBoot && curTplClean && !(curTplClean in appCtx.KNOWN_SB_TEMPLATES) && !sbChoices.some((c) => c.value === adv.secureBootTemplate || c.value.toLowerCase().replace(/[{}]/g, '') === curTplClean)
    );
    if (isUnknownCustomGuid) {
      sbChoices.push({ value: rawCurTplId, label: rawCurTplId.toUpperCase() });
    }
    const sbValue = !isGen1 && adv.secureBoot ? (isUnknownCustomGuid ? rawCurTplId : adv.secureBootTemplate) : 'off';
    const sbColsCls = sbChoices.length >= 4 ? 'cols-4' : sbChoices.length === 3 ? 'cols-3' : '';
    const sbPillsHtml = sbChoices
      .map((c) => {
        const optDisabled = sbBaseLocked || (c.value !== 'off' && sbTemplateLocked);
        return `<button type="button" class="isa-pill-btn${sbValue === c.value ? ' active' : ''}" data-security-sb-val="${appCtx.escapeHtmlText(c.value)}" ${optDisabled ? 'disabled' : ''}>${appCtx.escapeHtmlText(c.label)}</button>`;
      })
      .join('');

    const sbDesc = t('决定开机时允许启动哪些系统：Windows 选 Windows，Linux 或第三方签名系统选 UEFI / CA，PE、macOS 或未签名系统选关闭');
    const sbReason = isGen1
      ? t('仅第 2 代虚拟机支持安全启动')
      : secUnavailable
        ? t('当前无法读取安全设置')
        : isRunning
          ? t('需要先关闭虚拟机')
          : adv.shielding
            ? t('已由受防护模式锁定，需先关闭受防护模式才能更改')
            : '';
    const sbBlockingCondition = !sbCond.canModify ? sbCond : sbTemplateLocked ? sbTplCond : null;
    const sbDisabledReason = sbBlockingCondition
      ? sbBlockingCondition.reason || sbReason
      : noHostTemplates ? t('宿主机未提供可用的安全启动模板') : '';
    const encDesc = t('加密保存状态、快照内存文件以及跨宿主机实时迁移数据，开启时会自动启用 vTPM 并签发宿主机密钥');
    const encReason = isGen1
      ? t('仅第 2 代虚拟机支持状态与迁移加密')
      : secUnavailable
        ? t('当前无法读取安全设置')
        : isRunning
          ? t('需要先关闭虚拟机')
          : adv.shielding
            ? t('已由受防护模式锁定开启')
            : '';
    const shieldDesc = t('企业级隔离模式，会强制锁定安全启动、vTPM 与状态加密，并禁用控制台画面与增强会话，仅能通过 RDP 或 SSH 远程连接，个人单机通常无需开启');
    const shieldReason = isGen1
      ? t('仅第 2 代虚拟机支持受防护模式')
      : secUnavailable
        ? t('当前无法读取安全设置')
        : isRunning
          ? t('需要先关闭虚拟机')
          : '';
    const secReasonTone = isGen1 ? 'hard' : 'action';

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="settings-section-title${sbBaseLocked ? ' is-disabled' : ''}" style="margin-top:0;">
          ${appCtx.renderSettingLabelHtml(t('安全启动'), sbDesc, sbDisabledReason, sbBlockingCondition?.isHardUnsupported ? 'hard' : secReasonTone)}
        </div>
        <div class="isa-pill-track ${sbColsCls}${sbBaseLocked ? ' is-disabled' : ''}">
          ${sbPillsHtml}
        </div>
        <div class="isa-grid-2x2" style="margin-top:14px;">
          <div class="isa-card uniform-1row${canEditEnc ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('状态与迁移加密'), encDesc, !encCond.canModify ? ((encCond.source === 'server' && encCond.reason) ? encCond.reason : (encCond.reason || encReason)) : '', encCond.isHardUnsupported ? 'hard' : secReasonTone)}
              <div class="winui-switch ${encOn ? 'on' : ''}${canEditEnc ? '' : ' disabled is-locked'}" data-security-key="encryptState" data-custom-switch="true"${canEditEnc ? '' : ' aria-disabled="true"'}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
          <div class="isa-card uniform-1row${canEditShield ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('受防护模式'), shieldDesc, !shieldCond.canModify ? ((shieldCond.source === 'server' && shieldCond.reason) ? shieldCond.reason : (shieldCond.reason || shieldReason)) : '', shieldCond.isHardUnsupported ? 'hard' : secReasonTone)}
              <div class="winui-switch ${shieldOn ? 'on' : ''}${canEditShield ? '' : ' disabled is-locked'}" data-security-key="shielding" data-custom-switch="true"${canEditShield ? '' : ' aria-disabled="true"'}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
        </div>
      </div>
    `;

    const isStillOnSecurityTab = (targetVmId) =>
      (!targetVmId || appCtx.getVm()?.id === targetVmId) &&
      appCtx.state.navTarget === 'vm' &&
      appCtx.state.activeTabKey === 'advanced' &&
      appCtx.state.advancedSubKey === 'security';

    host.querySelectorAll('[data-security-sb-val]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        const targetVmId = vm && !vm._empty ? vm.id : '';
        const savingMap = (appCtx.state._secSavingByVm ||= {});
        if (targetVmId && savingMap[targetVmId]) return;
        const val = btn.getAttribute('data-security-sb-val');
        const vmAdvEntry = targetVmId ? appCtx.state.advSettingsByVm?.[targetVmId] : null;
        const prevSb = vmAdvEntry ? vmAdvEntry.secureBoot : appCtx.state.advSettings.secureBoot;
        const prevTpl = vmAdvEntry ? vmAdvEntry.secureBootTemplate : appCtx.state.advSettings.secureBootTemplate;
        const applySbValues = (sbVal, tplVal) => {
          if (targetVmId && appCtx.state.advSettingsByVm?.[targetVmId]) {
            appCtx.state.advSettingsByVm[targetVmId].secureBoot = sbVal;
            appCtx.state.advSettingsByVm[targetVmId].secureBootTemplate = tplVal;
          }
          if (!targetVmId || appCtx.getVm()?.id === targetVmId) {
            appCtx.state.advSettings.secureBoot = sbVal;
            appCtx.state.advSettings.secureBootTemplate = tplVal;
          }
        };
        const nextSb = val !== 'off';
        const nextTpl = val === 'off' ? prevTpl : val;
        applySbValues(nextSb, nextTpl);
        if (appCtx.serverAdapter.isLive && targetVmId) {
          savingMap[targetVmId] = true;
          const endSbWrite = appCtx.beginVmWrite?.(targetVmId, 'secureBoot');
          const endTplWrite = appCtx.beginVmWrite?.(targetVmId, 'secureBootTemplate');
          renderSecurityTab(host);
          appCtx.bindSettingsHostControls(host);
          try {
            let enabledSbInThisCall = false;
            if (val === 'off') {
              await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBoot', false);
            } else {
              if (!prevSb) {
                await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBoot', true);
                enabledSbInThisCall = true;
              }
              try {
                await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBootTemplate', val);
              } catch (tplErr) {
                if (enabledSbInThisCall) {
                  await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBoot', false).catch(() => {});
                }
                throw tplErr;
              }
            }
            appCtx.showNotice(t('已应用'));
          } catch (err) {
            applySbValues(prevSb, prevTpl);
            appCtx.showNotice(err, 'error', { fallback: t('保存安全启动设置失败') });
          } finally {
            delete savingMap[targetVmId];
            endSbWrite?.();
            endTplWrite?.();
            if (isStillOnSecurityTab(targetVmId)) {
              renderSecurityTab(host);
              appCtx.bindSettingsHostControls(host);
            }
          }
          return;
        }
        renderSecurityTab(host);
        appCtx.bindSettingsHostControls(host);
        appCtx.showNotice(t('已应用'));
      });
    });

    host.querySelectorAll('[data-security-key]').forEach((sw) => {
      sw.addEventListener('click', async () => {
        if (appCtx.isControlDisabled?.(sw)) return;
        const targetVmId = vm && !vm._empty ? vm.id : '';
        const savingMap = (appCtx.state._secSavingByVm ||= {});
        if (targetVmId && savingMap[targetVmId]) return;
        const key = sw.dataset.securityKey;
        if (key === 'encryptState') {
          if (!canEditEnc) return;
          const next = !adv.encryptState;
          if (appCtx.serverAdapter.isLive && targetVmId) {
            savingMap[targetVmId] = true;
            const endWrite = appCtx.beginVmWrite?.(targetVmId, 'encryptState');
            renderSecurityTab(host);
            appCtx.bindSettingsHostControls(host);
            try {
              await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'encryptState', next);
              appCtx.showNotice(t('已应用'));
            } catch (err) {
              appCtx.showNotice(err, 'error', { fallback: t('保存加密设置失败') });
            } finally {
              delete savingMap[targetVmId];
              endWrite?.();
              if (isStillOnSecurityTab(targetVmId)) {
                renderSecurityTab(host);
                appCtx.bindSettingsHostControls(host);
              }
            }
            return;
          }
          adv.encryptState = next;
          if (adv.encryptState) {
            adv.tpmEnabled = true;
            const mod = appCtx.devicesMod || (await appCtx.loadDevicesMod());
            mod.ensureVtpmHostKeyForVm(appCtx.state, vm, INITIAL_VTPM_BY_VM);
          }
        } else if (key === 'shielding') {
          if (!canEditShield) return;
          const next = !adv.shielding;
          if (appCtx.serverAdapter.isLive && targetVmId) {
            savingMap[targetVmId] = true;
            const endWrite = appCtx.beginVmWrite?.(targetVmId, 'shielding');
            renderSecurityTab(host);
            appCtx.bindSettingsHostControls(host);
            try {
              await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'shielding', next);
              appCtx.showNotice(t('已应用'));
            } catch (err) {
              appCtx.showNotice(err, 'error', { fallback: t('保存受防护模式失败') });
            } finally {
              delete savingMap[targetVmId];
              endWrite?.();
              if (isStillOnSecurityTab(targetVmId)) {
                renderSecurityTab(host);
                appCtx.bindSettingsHostControls(host);
              }
            }
            return;
          }
          adv.shielding = next;
          if (adv.shielding) {
            adv.secureBoot = true;
            adv.tpmEnabled = true;
            const mod = appCtx.devicesMod || (await appCtx.loadDevicesMod());
            mod.ensureVtpmHostKeyForVm(appCtx.state, vm, INITIAL_VTPM_BY_VM);
            adv.encryptState = true;
            adv.consoleSupport = false;
          }
        }
        if (isStillOnSecurityTab(targetVmId)) {
          renderSecurityTab(host);
          appCtx.bindSettingsHostControls(host);
          appCtx.showNotice(t('已应用'));
        }
      });
    });
  }

  // 高级 -> 其他 (PCIe 设备引导 + 完整 SCSI 命令集 + 开机数字小键盘)
  function renderCompatTab(host) {
    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const isRunning = !appCtx.isVmPoweredOff(vm);
    const compatSaving = Boolean(vm?.id && appCtx.state._compatSavingByVm?.[vm.id]);
    const adv = appCtx.state.advSettings;
    const pcieCfg = ((appCtx.state.pcieSettingsByVm ??= {})[vm.id] ??= { emulationEnabled: true, topology: '0', bootVpci: false, bootVpciAvailable: true });
    const rawBootAvail = vmDetail?.pcie ? (vmDetail.pcie.BootPciExpressAvailable ?? vmDetail.pcie.bootPciExpressAvailable) : undefined;
    const bootVpciUnavailable = isLive && !vmDetail?.pcie;
    const bootVpciUnsupported = isLive && vmDetail?.pcie != null && rawBootAvail === false;
    const bootVpciOn = !isGen1 && !bootVpciUnavailable && !bootVpciUnsupported && Boolean(pcieCfg.bootVpci);
    const bootVpciReason = isGen1
      ? t('仅第 2 代虚拟机支持通过 UEFI 加载 vPCI 驱动引导')
      : bootVpciUnsupported
        ? t('当前宿主机或虚拟机版本不支持 PCIe 设备引导')
        : bootVpciUnavailable
          ? t('当前无法读取此设置')
          : isRunning
            ? t('需要先关闭虚拟机')
            : '';

    const fullScsiUnavailable = isLive && (!vmDetail || vmDetail.allowFullScsiCommandSet === null || vmDetail.allowFullScsiCommandSet === undefined);
    const fullScsiOn = !fullScsiUnavailable && Boolean(adv.fullScsi);
    const hasSecurityData = !isLive || Boolean((vmDetail?.sec || vmDetail?.vtpm) && adv.vbsOptOut !== null && adv.vbsOptOut !== undefined);
    const isShielded = !isGen1 && Boolean(adv.shielding);
    const vbsOptOutOn = adv.vbsOptOut === true;
    const fullScsiSecMissing = !isGen1 && !fullScsiOn && !hasSecurityData;
    const fullScsiBlockedByPolicy = !isGen1 && !fullScsiOn && (isShielded || !vbsOptOutOn);
    const fullScsiReason = fullScsiUnavailable
      ? t('当前无法读取此设置')
      : fullScsiSecMissing
        ? t('当前无法读取安全与 VBS 状态，暂不可启用')
        : (!isGen1 && !fullScsiOn && isShielded)
          ? t('已在“高级 → 安全”开启受防护模式，需先关闭受防护模式并前往“设备 → vTPM”开启“禁用 VBS”')
          : (!isGen1 && !fullScsiOn && !vbsOptOutOn)
            ? (isRunning
                ? t('需先关闭虚拟机，再前往“设备 → vTPM”开启“禁用 VBS”后才能启用')
                : t('需先前往“设备 → vTPM”开启“禁用 VBS”后才能启用'))
            : isRunning
              ? t('需要先关闭虚拟机')
              : '';

    const numLockUnavailable = isLive && (!vmDetail || vmDetail.numLock === null || vmDetail.numLock === undefined);
    const numLockReason = numLockUnavailable
      ? t('当前无法读取此设置')
      : isRunning
        ? t('需要先关闭虚拟机')
        : '';

    let canEditPcieBoot = false;
    let canEditFullScsi = false;

    const cardsHtml = renderSchemaToggleCardsHtml('vm.advanced.other', {
      t,
      renderSettingLabelHtml: appCtx.renderSettingLabelHtml,
      resolveItem(item) {
        if (item.id === 'bootPciExpress') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !bootVpciUnavailable && !bootVpciUnsupported,
            canModify: !isGen1 && !isRunning && !bootVpciUnavailable && !bootVpciUnsupported,
            isHardUnsupported: isGen1 || bootVpciUnsupported,
            reason: bootVpciReason
          }));
          canEditPcieBoot = cond.canModify && !compatSaving;
          return {
            checked: bootVpciOn,
            cond,
            busy: compatSaving,
            locked: !canEditPcieBoot,
            fallbackReason: bootVpciReason,
            customAttrHtml: 'data-custom-switch="true"'
          };
        }
        if (item.id === 'fullScsi') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !fullScsiUnavailable,
            canModify: !fullScsiUnavailable && !isRunning && !fullScsiSecMissing && !fullScsiBlockedByPolicy,
            reason: fullScsiReason
          }));
          canEditFullScsi = cond.canModify && !compatSaving;
          return {
            checked: fullScsiOn,
            cond,
            busy: compatSaving,
            locked: !canEditFullScsi,
            fallbackReason: fullScsiReason,
            customAttrHtml: 'data-custom-switch="true"'
          };
        }
        if (item.id === 'numLock') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !numLockUnavailable,
            canModify: !(numLockUnavailable || isRunning),
            reason: numLockReason
          }));
          return {
            checked: !numLockUnavailable && adv.numLock,
            cond,
            fallbackReason: numLockReason
          };
        }
        return {};
      }
    });

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="isa-grid-2x2">
          ${cardsHtml}
        </div>
      </div>
    `;

    host.querySelectorAll('[data-compat-key]').forEach((sw) => {
      sw.addEventListener('click', () => {
        if (appCtx.isControlDisabled?.(sw)) return;
        const targetVmId = vm && !vm._empty ? vm.id : '';
        const savingMap = (appCtx.state._compatSavingByVm ||= {});
        if (targetVmId && savingMap[targetVmId]) return;
        const key = sw.dataset.compatKey;
        let nextVal = false;
        let prevVal = false;
        if (key === 'bootVpci') {
          if (!canEditPcieBoot) return;
          prevVal = Boolean(pcieCfg.bootVpci);
          nextVal = !prevVal;
          pcieCfg.bootVpci = nextVal;
        } else if (key === 'fullScsi') {
          if (!canEditFullScsi) return;
          prevVal = Boolean(adv.fullScsi);
          nextVal = !prevVal;
          adv.fullScsi = nextVal;
          if (targetVmId && appCtx.state.advSettingsByVm?.[targetVmId]) {
            appCtx.state.advSettingsByVm[targetVmId].fullScsi = nextVal;
          }
        } else {
          return;
        }
        const isStillOnCompatTab = () =>
          (!targetVmId || appCtx.getVm()?.id === targetVmId) &&
          appCtx.state.navTarget === 'vm' &&
          appCtx.state.activeTabKey === 'advanced' &&
          appCtx.state.advancedSubKey === 'compat';
        if (appCtx.serverAdapter.isLive && targetVmId) {
          savingMap[targetVmId] = true;
          const endWrite = appCtx.beginVmWrite?.(targetVmId, key === 'fullScsi' ? 'fullScsi' : null);
          renderCompatTab(host);
          appCtx.bindSettingsHostControls(host);
          Promise.resolve()
            .then(() => appCtx.serverAdapter.saveCompatSetting(targetVmId, key, nextVal))
            .then(() => appCtx.showNotice(t('已应用')))
            .catch((err) => {
              if (key === 'bootVpci') {
                if (appCtx.state.pcieSettingsByVm?.[targetVmId]) {
                  appCtx.state.pcieSettingsByVm[targetVmId].bootVpci = prevVal;
                }
                pcieCfg.bootVpci = prevVal;
              } else if (key === 'fullScsi') {
                if (appCtx.state.advSettingsByVm?.[targetVmId]) {
                  appCtx.state.advSettingsByVm[targetVmId].fullScsi = prevVal;
                }
                if (appCtx.getVm()?.id === targetVmId) {
                  appCtx.state.advSettings.fullScsi = prevVal;
                }
              }
              appCtx.showNotice(err, 'error', { fallback: t('保存兼容设置失败') });
            })
            .finally(() => {
              delete savingMap[targetVmId];
              endWrite?.();
              if (isStillOnCompatTab()) {
                renderCompatTab(host);
                appCtx.bindSettingsHostControls(host);
              }
            });
          return;
        }
        renderCompatTab(host);
        appCtx.bindSettingsHostControls(host);
        appCtx.showNotice(t('已应用'));
      });
    });
  }

  Object.assign(appCtx, {
    renderBootTab,
    renderCompatTab,
    renderConsoleTab,
    renderMemorySection,
    renderPowerTab,
    renderSecurityTab
  });
}
