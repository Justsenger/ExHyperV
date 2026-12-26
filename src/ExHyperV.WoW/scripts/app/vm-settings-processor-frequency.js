import { bindSliderKeys } from './slider-keys.js';
import { t, tf } from '../i18n.js';
import { PROCESSOR_SECTIONS } from '../ui-design-data.js';
import { getVmFieldCondition, PROCESSOR_MIN_VERSIONS } from '../vm-conditions.js';
import { isVmVersionBelow } from '../vm-state.js';

export function renderProcessorFrequency({ sec, appCtx, host, renderProcessorSection }) {
  sec.fields.forEach((f) => {
    if (f.savedValue === undefined) f.savedValue = f.value;
  });
  const freqVm = appCtx.getVm();
  const freqProcStates = freqVm?.id ? appCtx.state.procStatesByVm?.[freqVm.id] : null;
  const freqVmOff = appCtx.isVmPoweredOff(freqVm);
  const freqVmOffOrRunning = appCtx.isVmPoweredOffOrRunning(freqVm);
  const freqSaving = Boolean(freqVm?.id && appCtx.state._procSavingByVm?.[freqVm.id]);
  const freqVmDetail = freqVm?.id ? (appCtx.getVmDetail?.(freqVm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[freqVm.id] ?? null) : null;
  const getFreqFieldLocalLock = (fieldObj) => {
    if (!fieldObj) return { disabled: true, reason: t('当前无法读取此设置'), tone: 'action' };
    const obs = appCtx.resolveObservationDisabled(freqProcStates, fieldObj.id);
    if (obs) return { disabled: true, reason: obs.reason, tone: obs.tone };
    const minVer = PROCESSOR_MIN_VERSIONS[fieldObj.id];
    if (minVer && isVmVersionBelow(freqVm, minVer)) {
      return { disabled: true, reason: tf('需要虚拟机配置版本 {0} 或更高', minVer), tone: 'hard' };
    }
    if (fieldObj.id === 'PerfCpuFreqCapMhz') {
      if (!freqVmOff) return { disabled: true, reason: t('需要先关闭虚拟机'), tone: 'action' };
    } else if (!freqVmOffOrRunning) {
      return { disabled: true, reason: t('虚拟机处于关机或运行状态时才能修改此项'), tone: 'action' };
    }
    if (freqSaving) return { disabled: true, reason: '', tone: 'action' };
    return { disabled: false, reason: '', tone: 'action' };
  };
  const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);
  const getFreqFieldLock = (fieldObj) => {
    if (!fieldObj) return { disabled: true, reason: t('当前无法读取此设置'), tone: 'action' };
    const cond = getVmFieldCondition(freqVm, freqVmDetail, `Processor.${fieldObj.id}`, () => {
      const local = getFreqFieldLocalLock(fieldObj);
      return { canModify: !local.disabled, reason: local.reason, isHardUnsupported: local.tone === 'hard' };
    });
    if (cond.source === 'server') {
      if (!cond.canModify) {
        return { disabled: true, reason: cond.reason, tone: cond.isHardUnsupported ? 'hard' : 'action' };
      }
      return { disabled: freqSaving, reason: '', tone: 'action' };
    }
    return getFreqFieldLocalLock(fieldObj);
  };
  const getF = (id) => sec.fields.find((f) => f.id === id);
  const minF = getF('PerfCpuFreqMinMhz');
  const capF = getF('PerfCpuFreqCapMhz');
  const desF = getF('PerfCpuFreqDesiredMhz');
  const eppF = getF('PerfCpuEnergyPerformancePreference');
  const winF = getF('PerfCpuAutonomousActivityWindow');
  const ignF = getF('PerfCpuIgnoreHostMaxFrequency');
  const desLock = getFreqFieldLock(desF);
  const eppLock = getFreqFieldLock(eppF);
  const ignLock = getFreqFieldLock(ignF);
  const isManualTarget = (parseInt(desF?.value || '0', 10) || 0) > 0;

  const FREQ_MIN_MHZ = 400;
  const FREQ_MAX_MHZ = 10000;
  const FREQ_STEP_MHZ = 100;
  const FREQ_STEPS = (FREQ_MAX_MHZ - FREQ_MIN_MHZ) / FREQ_STEP_MHZ; // 96 -> 97 values (400..10000)

  const freqToPos = (mhz, allowAuto) => {
    const n = parseInt(mhz || '0', 10) || 0;
    if (allowAuto) {
      if (n <= 0) return 0;
      const clamped = Math.max(FREQ_MIN_MHZ, Math.min(FREQ_MAX_MHZ, n));
      return 1 + Math.round((clamped - FREQ_MIN_MHZ) / FREQ_STEP_MHZ);
    }
    const clamped = Math.max(FREQ_MIN_MHZ, Math.min(FREQ_MAX_MHZ, n || FREQ_MIN_MHZ));
    return Math.round((clamped - FREQ_MIN_MHZ) / FREQ_STEP_MHZ);
  };

  const posToFreq = (pos, allowAuto) => {
    if (allowAuto) {
      if (pos <= 0) return 0;
      return FREQ_MIN_MHZ + (pos - 1) * FREQ_STEP_MHZ;
    }
    return FREQ_MIN_MHZ + pos * FREQ_STEP_MHZ;
  };

  const calcFreqInputWidthCh = (str) => {
    const visualLen = [...String(str || t('自动'))].reduce(
      (acc, ch) => acc + (/[\u4e00-\u9fff]/.test(ch) ? 2 : 1),
      0
    );
    return `${Math.max(2.6, visualLen + 0.6)}ch`;
  };

  const renderFreqSliderCard = (f, allowAuto = true) => {
    const lock = getFreqFieldLock(f);
    const isDis = lock.disabled;
    const maxPos = allowAuto ? FREQ_STEPS + 1 : FREQ_STEPS;
    const val = parseInt(f.value || '0', 10) || 0;
    const pos = freqToPos(val, allowAuto);
    const ratio = (pos / Math.max(1, maxPos)).toFixed(4);
    const dispVal = allowAuto && val <= 0 ? '' : String(val);
    const placeholderText = allowAuto ? t('自动') : '3500';
    const tipText = allowAuto && val <= 0 ? t('自动（不限制）') : `${val} MHz`;
    const titleAttr = lock.reason ? `title="${appCtx.escapeHtmlText(lock.reason)}"` : '';
    return `
      <div class="energy-card compact-head-mode${isDis ? ' is-disabled' : ''}" data-freq-slider-card="${f.id}" ${titleAttr}>
        <div class="energy-card-head">
          ${appCtx.renderSettingLabelHtml(t(f.title), t(f.desc), lock.reason, lock.tone)}
          <div class="energy-val-inline">
            <input
              type="text"
              class="energy-num-input compact-num"
              data-freq-slider-input="${f.id}"
              data-allow-auto="${allowAuto ? '1' : '0'}"
              value="${dispVal}"
              placeholder="${placeholderText}"
              style="width:${calcFreqInputWidthCh(dispVal || placeholderText)};max-width:none;"
              ${isDis ? 'disabled' : ''}
            />
            <span class="energy-num-unit" data-freq-unit="${f.id}" style="${allowAuto && val <= 0 ? 'display:none;' : ''}">MHz</span>
          </div>
        </div>
        <div
          class="winui-energy-slider mode-fader thumb-slim-bar${isDis ? ' is-disabled' : ''}"
          data-freq-slider="${f.id}"
          data-allow-auto="${allowAuto ? '1' : '0'}"
          style="--energy-ratio:${ratio};"
          role="slider"
          aria-valuemin="0"
          aria-valuemax="${maxPos}"
          aria-valuenow="${pos}"
          aria-disabled="${isDis}"
          tabindex="${isDis ? '-1' : '0'}"
        >
          <div class="winui-energy-tooltip" data-freq-tooltip="${f.id}">${tipText}</div>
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
  };

  const renderStepperCard = (f, span2 = false) => {
    const lock = getFreqFieldLock(f);
    const isDis = lock.disabled;
    const titleAttr = lock.reason ? `title="${appCtx.escapeHtmlText(lock.reason)}"` : '';
    return `
      <div class="isa-card uniform-1row ${span2 ? 'span-2' : ''}${isDis ? ' is-disabled' : ''}" data-freq-stepper="${f.id}" ${titleAttr}>
        <div class="isa-card-row">
          ${appCtx.renderSettingLabelHtml(t(f.title), t(f.desc), lock.reason, lock.tone)}
          <div class="isa-num-box">
            <button type="button" class="isa-num-step" data-step-dir="-1" title="${t('减小')}" ${isDis ? 'disabled' : ''}>
              <span class="fi" style="font-size:12px;">&#xE738;</span>
            </button>
            <input type="text" class="isa-num-input" value="${appCtx.escapeHtmlText(f.value)}" placeholder="${appCtx.escapeHtmlText(t(f.placeholder || ''))}" ${isDis ? 'disabled' : ''} />
            <button type="button" class="isa-num-step" data-step-dir="1" title="${t('增大')}" ${isDis ? 'disabled' : ''}>
              <span class="fi" style="font-size:12px;">&#xE710;</span>
            </button>
          </div>
        </div>
      </div>
    `;
  };

  const modeLabel = appCtx.renderSettingLabelHtml(
    t('调频方式'),
    t('智能调频：随负载高低自动升降频（推荐）。\n固定频率：尽量稳定跑在指定的目标频率上。'),
    desLock.reason,
    desLock.tone
  );

  const eppVal = String(eppF.value ?? '');
  const eppPos = eppVal === '' ? 0 : 256 - Math.max(0, Math.min(255, parseInt(eppVal, 10) || 0));
  const formatEppLabel = (pos) => {
    if (pos <= 0) return t('自动');
    if (pos === 1) return t('节能优先');
    if (pos <= 85) return t('偏节能');
    if (pos <= 171) return t('均衡');
    if (pos < 256) return t('偏性能');
    return t('性能优先');
  };
  const eppRatio = (eppPos / 256).toFixed(4);

  host.innerHTML = `
    <div class="proc-group-stack">
      <div class="isa-grid-2x2">
        ${renderFreqSliderCard(minF, true)}
        ${renderFreqSliderCard(capF, true)}

        <div class="isa-card uniform-1row span-2${desLock.disabled ? ' is-disabled' : ''}"${desLock.reason ? ` title="${appCtx.escapeHtmlText(desLock.reason)}"` : ''}>
          <div class="isa-card-row">
            ${modeLabel}
            <div class="isa-pill-track" style="width:310px;flex-shrink:0;">
              <button type="button" class="isa-pill-btn ${!isManualTarget ? 'active' : ''}${desLock.disabled ? ' is-disabled' : ''}" data-freq-mode="auto" ${desLock.disabled ? 'disabled aria-disabled="true"' : ''}>${t('智能调频')}</button>
              <button type="button" class="isa-pill-btn ${isManualTarget ? 'active' : ''}${desLock.disabled ? ' is-disabled' : ''}" data-freq-mode="manual" ${desLock.disabled ? 'disabled aria-disabled="true"' : ''}>${t('固定频率')}</button>
            </div>
          </div>
        </div>

        ${isManualTarget
            ? renderFreqSliderCard(desF, false)
            : `<div class="isa-card uniform-1row span-2${eppLock.disabled ? ' is-disabled' : ''}"${eppLock.reason ? ` title="${appCtx.escapeHtmlText(eppLock.reason)}"` : ''}>
                <div class="isa-card-row">
                  ${appCtx.renderSettingLabelHtml(t(eppF.title), t(eppF.desc), eppLock.reason, eppLock.tone)}
                  <div
                    class="winui-energy-slider mode-fader thumb-slim-bar${eppLock.disabled ? ' is-disabled' : ''}"
                    id="freqEppSlider"
                    style="--energy-ratio:${eppRatio};width:310px;flex-shrink:0;"
                    role="slider"
                    aria-valuemin="0"
                    aria-valuemax="256"
                    aria-valuenow="${eppPos}"
                    aria-disabled="${eppLock.disabled}"
                    tabindex="${eppLock.disabled ? '-1' : '0'}"
                  >
                    <div class="winui-energy-tooltip" id="freqEppTooltip">${formatEppLabel(eppPos)}</div>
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
              </div>
              ${renderStepperCard(winF)}`}

        <div class="isa-card uniform-1row${ignLock.disabled ? ' is-disabled' : ''}"${ignLock.reason ? ` title="${appCtx.escapeHtmlText(ignLock.reason)}"` : ''}>
          <div class="isa-card-row">
            ${appCtx.renderSettingLabelHtml(t(ignF.title), t(ignF.desc), ignLock.reason, ignLock.tone)}
            <div class="winui-switch ${ignF.value ? 'on' : ''}${ignLock.disabled ? ' disabled is-locked' : ''}" data-proc-field-id="${appCtx.escapeHtmlText(ignF.id)}"${ignLock.disabled ? ' aria-disabled="true"' : ''}>
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>
      </div>
    </div>
  `;
  appCtx.setPageTabsTrailingAction(
    `<button class="winui-btn" id="procGroupRevertBtn" ${isSecDirty() && !freqSaving ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="procGroupApplyBtn" ${isSecDirty() && !freqSaving ? '' : 'disabled'} type="button">${t('应用')}</button>`,
    null
  );

  const syncDirtyBtns = () => {
    const dirty = isSecDirty();
    const activeVmId = appCtx.getVm()?.id;
    const saving = Boolean(activeVmId && appCtx.state._procSavingByVm?.[activeVmId]);
    const rev = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupRevertBtn'));
    const app = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupApplyBtn'));
    if (rev) rev.disabled = !dirty || saving;
    if (app) app.disabled = !dirty || saving;
  };

  host.querySelectorAll('[data-freq-slider]').forEach((sliderEl) => {
    const fid = sliderEl.getAttribute('data-freq-slider');
    const allowAuto = sliderEl.getAttribute('data-allow-auto') === '1';
    const fieldObj = getF(fid);
    if (!fieldObj || getFreqFieldLock(fieldObj).disabled) return;
    const maxPos = allowAuto ? FREQ_STEPS + 1 : FREQ_STEPS;
    const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
    let dragging = false;
    let grabOffsetPx = 0;

    const applyFreqMhz = (mhz, fromInput = false) => {
      const clean = Math.max(0, Math.min(20000, parseInt(mhz, 10) || 0));
      const finalVal = allowAuto ? clean : Math.max(FREQ_MIN_MHZ, clean);
      fieldObj.value = String(finalVal);
      const pos = freqToPos(finalVal, allowAuto);
      const ratio = (pos / Math.max(1, maxPos)).toFixed(4);
      sliderEl.style.setProperty('--energy-ratio', ratio);
      sliderEl.setAttribute('aria-valuenow', String(pos));

      const tip = host.querySelector(`[data-freq-tooltip="${fid}"]`);
      if (tip) tip.textContent = allowAuto && finalVal <= 0 ? t('自动（不限制）') : `${finalVal} MHz`;

      const unitEl = host.querySelector(`[data-freq-unit="${fid}"]`);
      if (unitEl) unitEl.style.display = allowAuto && finalVal <= 0 ? 'none' : '';

      if (!fromInput) {
        const inp = host.querySelector(`[data-freq-slider-input="${fid}"]`);
        if (inp) {
          const disp = allowAuto && finalVal <= 0 ? '' : String(finalVal);
          inp.value = disp;
          inp.style.width = calcFreqInputWidthCh(disp || (allowAuto ? t('自动') : '3500'));
        }
      }
      syncDirtyBtns();
    };

    const updateFromX = (clientX) => {
      const rect = sliderEl.getBoundingClientRect();
      const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
      const usableW = Math.max(1, rect.width - thumbW);
      const x = clientX - rect.left - grabOffsetPx;
      const r = Math.max(0, Math.min(1, x / usableW));
      const pos = Math.round(r * maxPos);
      applyFreqMhz(posToFreq(pos, allowAuto));
    };

    bindSliderKeys(sliderEl, pos => applyFreqMhz(posToFreq(pos, allowAuto)));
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
        updateFromX(e.clientX);
      }
      sliderEl.setPointerCapture(e.pointerId);
    });
    sliderEl.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      updateFromX(e.clientX);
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

    const inp = host.querySelector(`[data-freq-slider-input="${fid}"]`);
    if (inp) {
      inp.addEventListener('input', () => {
        const raw = inp.value.replace(/[^\d]/g, '');
        inp.value = raw;
        inp.style.width = calcFreqInputWidthCh(raw || (allowAuto ? t('自动') : '3500'));
        if (raw === '' && allowAuto) {
          applyFreqMhz(0, true);
          return;
        }
        const parsed = parseInt(raw, 10);
        if (!Number.isNaN(parsed)) {
          applyFreqMhz(parsed, true);
        }
      });
      inp.addEventListener('blur', () => {
        const val = parseInt(inp.value || '0', 10) || 0;
        applyFreqMhz(allowAuto ? val : Math.max(FREQ_MIN_MHZ, val), false);
      });
    }
  });

  const eppSlider = host.querySelector('#freqEppSlider');
  if (eppSlider && !eppLock.disabled) {
    const thumbEl = eppSlider.querySelector('.winui-energy-thumb');
    let dragging = false;
    let grabOffsetPx = 0;
    const applyEppPos = (pos) => {
      const clamped = Math.max(0, Math.min(256, pos));
      eppF.value = clamped <= 0 ? '' : String(256 - clamped);
      const ratio = (clamped / 256).toFixed(4);
      eppSlider.style.setProperty('--energy-ratio', ratio);
      eppSlider.setAttribute('aria-valuenow', String(clamped));
      const tip = host.querySelector('#freqEppTooltip');
      if (tip) tip.textContent = formatEppLabel(clamped);
      syncDirtyBtns();
    };
    const updateFromX = (clientX) => {
      const rect = eppSlider.getBoundingClientRect();
      const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
      const usableW = Math.max(1, rect.width - thumbW);
      const x = clientX - rect.left - grabOffsetPx;
      const r = Math.max(0, Math.min(1, x / usableW));
      applyEppPos(Math.round(r * 256));
    };
    bindSliderKeys(eppSlider, applyEppPos);
    eppSlider.addEventListener('pointerdown', (e) => {
      if (e.button !== 0) return;
      e.preventDefault();
      eppSlider.focus({ preventScroll: true });
      dragging = true;
      eppSlider.classList.add('is-dragging');
      const thumbRect = thumbEl?.getBoundingClientRect();
      if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
        grabOffsetPx = e.clientX - thumbRect.left;
      } else {
        grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
        updateFromX(e.clientX);
      }
      eppSlider.setPointerCapture(e.pointerId);
    });
    eppSlider.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      updateFromX(e.clientX);
    });
    const endDrag = (e) => {
      if (!dragging) return;
      dragging = false;
      eppSlider.classList.remove('is-dragging');
      try {
        eppSlider.releasePointerCapture(e.pointerId);
      } catch {}
    };
    eppSlider.addEventListener('pointerup', endDrag);
    eppSlider.addEventListener('pointercancel', endDrag);
  }

  host.querySelectorAll('[data-freq-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (desLock.disabled || btn.disabled) return;
      const mode = btn.getAttribute('data-freq-mode');
      if (mode === 'auto') {
        if ((parseInt(desF.value || '0', 10) || 0) > 0) {
          appCtx.state.lastDesiredFreqMhz = desF.value;
        }
        desF.value = '';
      } else {
        const minValNum = parseInt(minF.value || '0', 10) || 0;
        desF.value = appCtx.state.lastDesiredFreqMhz || (minValNum > 0 ? String(minValNum) : '3500');
      }
      renderProcessorSection(host, sec);
      appCtx.bindSettingsHostControls(host);
    });
  });

  host.querySelectorAll('[data-freq-stepper]').forEach((card) => {
    const field = getF(card.getAttribute('data-freq-stepper'));
    if (!field || getFreqFieldLock(field).disabled) return;
    const input = card.querySelector('.isa-num-input');
    input?.addEventListener('input', () => {
      field.value = input.value;
      syncDirtyBtns();
    });
    card.querySelectorAll('[data-step-dir]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const dir = Number(btn.getAttribute('data-step-dir'));
        const curVal = parseInt(input.value || '0', 10) || 0;
        const step = field.id === 'PerfCpuEnergyPerformancePreference' ? 5 : field.id === 'PerfCpuAutonomousActivityWindow' ? 1 : 100;
        const minV = field.id === 'PerfCpuFreqDesiredMhz' ? 100 : (field.min ?? 0);
        const next = Math.max(minV, Math.min(field.max ?? 99999, curVal + dir * step));
        input.value = String(next);
        field.value = String(next);
        syncDirtyBtns();
      });
    });
  });

  host.querySelectorAll('[data-proc-field-id]').forEach((sw) => {
    sw.addEventListener('click', () => {
      setTimeout(syncDirtyBtns, 0);
    });
  });

  document.getElementById('procGroupRevertBtn')?.addEventListener('click', () => {
    sec.fields.forEach((f) => {
      f.value = f.savedValue;
    });
    renderProcessorSection(host, sec);
    appCtx.bindSettingsHostControls(host);
  });

  document.getElementById('procGroupApplyBtn')?.addEventListener('click', () => {
    const minMhz = parseInt(minF?.value || '0', 10) || 0;
    const capMhz = parseInt(capF?.value || '0', 10) || 0;
    const desMhz = parseInt(desF?.value || '0', 10) || 0;
    if (minMhz > 0 && capMhz > 0 && minMhz > capMhz) {
      appCtx.showNotice(tf('CPU 频率下限（{0} MHz）不能超过上限（{1} MHz）', minMhz, capMhz), 'warning');
      return;
    }
    if (desMhz > 0 && capMhz > 0 && desMhz > capMhz) {
      appCtx.showNotice(tf('期望频率（{0} MHz）不能超过上限（{1} MHz）', desMhz, capMhz), 'warning');
      return;
    }
    if (desMhz > 0 && minMhz > 0 && desMhz < minMhz) {
      appCtx.showNotice(tf('期望频率（{0} MHz）不能低于下限（{1} MHz）', desMhz, minMhz), 'warning');
      return;
    }
    const curVm = appCtx.getVm();
    const changedKeys = [];
    const vals = {};
    sec.fields.forEach((f) => {
      if (f.value !== f.savedValue) {
        changedKeys.push(f.id);
        if (f.kind === 'toggle') vals[f.id] = Boolean(f.value);
        else if (f.kind === 'stepper') vals[f.id] = f.value === '' || f.value == null ? null : Number(f.value);
        else vals[f.id] = f.value === '' ? null : f.value;
      }
    });
    if (appCtx.serverAdapter.isLive && curVm && !curVm._empty && changedKeys.length > 0) {
      const targetVmId = curVm.id;
      const savingMap = (appCtx.state._procSavingByVm ||= {});
      if (savingMap[targetVmId]) return;
      savingMap[targetVmId] = true;
      const revBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupRevertBtn'));
      const appBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupApplyBtn'));
      if (revBtn) revBtn.disabled = true;
      if (appBtn) appBtn.disabled = true;
      const submitted = Object.fromEntries(sec.fields.map((f) => [f.id, f.value]));
      const endWrite = appCtx.beginVmWrite?.(targetVmId);
      const isStillOnFreq = () =>
        appCtx.getVm()?.id === targetVmId &&
        appCtx.state.navTarget === 'vm' &&
        appCtx.state.activeTabKey === 'processor' &&
        PROCESSOR_SECTIONS[appCtx.state.processorSectionIdx] === sec;
      Promise.resolve()
        .then(() => appCtx.serverAdapter.saveProcessorSettings(targetVmId, vals, changedKeys))
        .then(() => {
          if (appCtx.getVm()?.id === targetVmId) {
            sec.fields.forEach((f) => {
              if (f.id in submitted) {
                f.value = submitted[f.id];
                f.savedValue = submitted[f.id];
              }
            });
          }
          appCtx.showNotice(t('已应用'));
        })
        .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存 CPU 频率设置失败') }))
        .finally(() => {
          delete savingMap[targetVmId];
          endWrite?.();
          if (isStillOnFreq()) {
            renderProcessorSection(host, sec);
            appCtx.bindSettingsHostControls(host);
          }
        });
      return;
    }
    sec.fields.forEach((f) => {
      f.savedValue = f.value;
    });
    renderProcessorSection(host, sec);
    appCtx.bindSettingsHostControls(host);
    appCtx.showNotice(t('已应用'));
  });
  return;
}
