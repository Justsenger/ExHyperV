import { isEnglish, t, tf, tk } from './i18n.js';
import { isVmPoweredOff, isVmPoweredOffOrRunning } from './vm-state.js';
import { getVmFieldCondition } from './vm-conditions.js';

let HOST_THREADS = 12;

const FIELD_META = {
  Count: {
    zh: tk('核心数 (vCPU)'),
    en: 'Processors (vCPU)',
    min: 1,
    max: HOST_THREADS,
    unit: '',
    runtime: false,
    descZh: tk('分给虚拟机的逻辑 CPU 数量'),
    descEn: 'Logical processors visible to the VM.'
  },
  Reservation: {
    zh: tk('预留 (%)'),
    en: 'Reserve (%)',
    min: 0,
    max: 100,
    unit: '%',
    runtime: true,
    descZh: tk('宿主机繁忙时也尽量保底留给这台虚拟机的 CPU 算力比例'),
    descEn: 'Minimum processor capacity reserved for the VM.'
  },
  Limit: {
    zh: tk('限制 (%)'),
    en: 'Limit (%)',
    min: 0,
    max: 100,
    unit: '%',
    runtime: true,
    descZh: tk('限制这台虚拟机可使用的 CPU 资源比例'),
    descEn: 'Maximum processor capacity set for the VM.'
  },
  RelativeWeight: {
    zh: tk('权重'),
    en: 'Relative weight',
    min: 1,
    max: 10000,
    unit: '',
    runtime: true,
    descZh: tk('多台虚拟机争抢 CPU 时的分配优先级，数值越大分得越多'),
    descEn: 'Scheduling priority when VMs contend for CPU. Higher values receive more cycles (default 100).'
  }
};

const KEYS = ['Count', 'Reservation', 'Limit', 'RelativeWeight'];

export function parseCpuPercent(input) {
  const raw = input.trim();
  if (!/^(?:[0-9]+(?:\.[0-9]{0,3})?|\.[0-9]{1,3})$/.test(raw)) return NaN;
  const value = Number(raw);
  return value <= 100 ? value : NaN;
}

function markInvalidPercent(input, invalid) {
  if (invalid) input.setAttribute('aria-invalid', 'true');
  else input.removeAttribute('aria-invalid');
  input.style.color = invalid ? 'var(--error, #e04b39)' : '';
  input.title = invalid ? t('请输入 0 到 100 之间的百分比，使用小数点，最多保留三位小数。') : '';
}

function clampInt(raw, min, max, fallback) {
  const n = parseInt(String(raw ?? '').trim(), 10);
  if (Number.isNaN(n)) return fallback;
  return Math.max(min, Math.min(max, n));
}

function getVmStore(state, vm) {
  if (!state.computeByVm) state.computeByVm = {};
  if (!state.computeByVm[vm.id]) {
    const base = {
      Count: clampInt(vm.cores, 1, HOST_THREADS, 8),
      Reservation: 0,
      Limit: 100,
      RelativeWeight: 100
    };
    state.computeByVm[vm.id] = {
      saved: { ...base },
      draft: { ...base }
    };
  }
  return state.computeByVm[vm.id];
}

export function isComputeSectionDirty(state, vm) {
  if (!vm) return false;
  const store = getVmStore(state, vm);
  return KEYS.some((k) => store.draft[k] !== store.saved[k]);
}

export function getSavedComputeCores(state, vm) {
  return getVmStore(state, vm).saved.Count;
}

// Convert actual value -> normalized ratio 0..1
function valueToRatio(key, val) {
  if (key === 'RelativeWeight') {
    const clamped = Math.max(1, Math.min(10000, val));
    return Math.max(0, Math.min(1, Math.log10(clamped) / 4));
  }
  const m = FIELD_META[key];
  return Math.max(0, Math.min(1, (val - m.min) / (m.max - m.min)));
}

// Convert normalized ratio 0..1 -> integer field value
function ratioToValue(key, ratio) {
  const r = Math.max(0, Math.min(1, ratio));
  if (key !== 'RelativeWeight') {
    const m = FIELD_META[key];
    return Math.round(m.min + r * (m.max - m.min));
  }
  const v = Math.round(Math.pow(10, r * 4));
  if (v <= 20) return Math.max(1, v);
  if (v <= 100) return Math.round(v / 5) * 5;
  if (v <= 500) return Math.round(v / 10) * 10;
  if (v <= 2000) return Math.round(v / 50) * 50;
  return Math.min(10000, Math.round(v / 200) * 200);
}

function escapeComputeHtml(text = '') {
  return String(text ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function resolveComputeFieldLock(key, vm, vmDetail = null, isRootScheduler = false) {
  const m = FIELD_META[key];
  if (!m) return { disabled: false, reason: '', tone: 'action' };
  if (isRootScheduler && (key === 'Reservation' || key === 'Limit' || key === 'RelativeWeight')) {
    return { disabled: true, reason: '', tone: 'hard' };
  }
  const cond = getVmFieldCondition(vm, vmDetail, `Processor.${key}`, () => {
    if (!m.runtime) {
      if (!isVmPoweredOff(vm)) {
        return { canModify: false, reason: t('需要先关闭虚拟机') };
      }
      return { canModify: true, reason: '' };
    }
    if (!isVmPoweredOffOrRunning(vm)) {
      return { canModify: false, reason: t('虚拟机处于关机或运行状态时才能修改此项') };
    }
    return { canModify: true, reason: '' };
  });
  return {
    disabled: !cond.canModify,
    reason: cond.canModify ? '' : cond.reason,
    tone: cond.isHardUnsupported ? 'hard' : 'action'
  };
}

function renderLabelHtml(key, isEn, disabledReason = '', reasonTone = 'action') {
  const m = FIELD_META[key];
  const title = escapeComputeHtml(t(m.zh));
  const desc = escapeComputeHtml(t(m.descZh));
  const safeReason = disabledReason ? escapeComputeHtml(disabledReason) : '';
  const reasonAttrs = safeReason ? ` data-info-reason="${safeReason}" data-info-tone="${escapeComputeHtml(reasonTone || 'action')}"` : '';
  const titleAttr = [desc, safeReason].filter(Boolean).join('\n\n');
  return `
    <div class="setting-label-grid">
      <span class="setting-label-title">${title}</span>
      <button class="setting-info-btn" data-info-desc="${desc}"${reasonAttrs} title="${titleAttr}" type="button">
        <span class="fi" style="font-size:15px;">&#xE946;</span>
      </button>
    </div>
  `;
}

function formatCores(val) {
  return Number.isInteger(val) ? String(val) : val.toFixed(1).replace(/\.0$/, '');
}

function formatWeightMult(val) {
  const mult = val / 100;
  if (mult < 1) return mult.toFixed(2).replace(/\.?0+$/, '');
  return mult.toFixed(1).replace(/\.0$/, '');
}

function getCoupledConstraint(key, draft) {
  if (key === 'Reservation' && draft.Limit < FIELD_META.Reservation.max) {
    return {
      markerVal: draft.Limit,
      ratio: valueToRatio('Reservation', draft.Limit),
      atBound: draft.Reservation >= draft.Limit,
      reason: tf('不能高于限制 {0}%', draft.Limit)
    };
  }
  if (key === 'Limit' && draft.Reservation > FIELD_META.Limit.min) {
    return {
      markerVal: draft.Reservation,
      ratio: valueToRatio('Limit', draft.Reservation),
      atBound: draft.Limit <= draft.Reservation,
      reason: tf('不能低于预留 {0}%', draft.Reservation)
    };
  }
  return null;
}

function formatComputeHint(key, draft, isEn, isTooltip = false, hittingConstraint = false) {
  const count = draft.Count || 1;
  const val = draft[key];
  let baseHint;
  if (key === 'Count') {
    const pct = Math.round((val / HOST_THREADS) * 100);
    baseHint = tf('占宿主机 {0}%', pct);
  } else if (key === 'Reservation') {
    const eff = formatCores((count * val) / 100);
    baseHint = tf('保底约 {0} 核心', eff);
  } else if (key === 'Limit') {
    const eff = formatCores((count * val) / 100);
    baseHint = tf('封顶约 {0} 核心', eff);
  } else {
    const mult = formatWeightMult(val);
    if (val === 100) baseHint = t('繁忙时均分 CPU（标准）');
    else if (val < 100) baseHint = tf('繁忙时少分 CPU（{0}x）', mult);
    else baseHint = tf('繁忙时多抢 CPU（{0}x）', mult);
  }
  if (isTooltip) {
    const constraint = getCoupledConstraint(key, draft);
    if (constraint && (hittingConstraint || constraint.atBound)) {
      return `${baseHint}${t('，')}${constraint.reason}`;
    }
  }
  return baseHint;
}

const WEIGHT_TIERS = [
  { value: 50, zh: tk('低'), en: 'Low' },
  { value: 100, zh: tk('标准'), en: 'Normal' },
  { value: 200, zh: tk('高'), en: 'High' },
  { value: 500, zh: tk('极高'), en: 'Max' }
];

// Custom WinUI3-style Energy Bar + Grippable Rectangular Thumb (Grid + Track Border + Fill Border + Thumb Border)
function renderCustomEnergyBarHtml(key, draft, disabled, variant, flags, thumbStyle, isEn) {
  const val = draft[key];
  const sizeCls = flags.jumboSize ? 'is-jumbo' : '';
  if (key === 'RelativeWeight' && flags.weightPresetMode) {
    const buttons = WEIGHT_TIERS.map((tier) => {
      const active = val === tier.value;
      return `<button class="weight-tier-btn ${active ? 'active' : ''}" data-weight-tier="${tier.value}" ${disabled ? 'disabled aria-disabled="true"' : ''} type="button">${t(tier.zh)}</button>`;
    }).join('');
    return `<div class="weight-tier-bar ${sizeCls} ${disabled ? 'is-disabled' : ''}" data-weight-tier-bar>${buttons}</div>`;
  }
  const ratio = valueToRatio(key, val).toFixed(4);
  const modeCls =
    variant === 'energy-fader'
      ? 'mode-fader'
      : variant === 'energy-cells'
        ? 'mode-cells'
        : 'mode-grip';
  const thumbCls = `thumb-${thumbStyle || 'slim-bar'}`;
  const tooltipHtml = flags.dragTooltip
    ? `<div class="winui-energy-tooltip" data-compute-tooltip="${key}">${escapeComputeHtml(formatComputeHint(key, draft, isEn, true))}</div>`
    : '';
  const constraint = getCoupledConstraint(key, draft);
  const constraintHtml =
    key === 'Reservation' || key === 'Limit'
      ? `<div class="winui-energy-constraint" data-compute-constraint="${key}" style="position:absolute;top:0;bottom:0;width:2px;pointer-events:none;background:color-mix(in srgb, var(--TextFillColorPrimaryBrush) 45%, transparent);${
          constraint
            ? `display:block;left:calc(var(--thumb-w, 12px) / 2 + ${constraint.ratio.toFixed(4)} * (100% - var(--thumb-w, 12px)) - 1px);`
            : 'display:none;'
        }"></div>`
      : '';
  return `
    <div
      class="winui-energy-slider ${modeCls} ${sizeCls} ${thumbCls} ${disabled ? 'is-disabled' : ''}"
      data-custom-slider="${key}"
      style="--energy-ratio:${ratio};"
      role="slider"
      aria-valuemin="${FIELD_META[key].min}"
      aria-valuemax="${FIELD_META[key].max}"
      aria-valuenow="${val}"
      aria-disabled="${disabled}"
      tabindex="${disabled ? '-1' : '0'}"
    >
      ${tooltipHtml}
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
        ${constraintHtml}
        <div class="winui-energy-cells-overlay"></div>
      </div>
      <div class="winui-energy-thumb">
        <span class="thumb-grip"></span>
      </div>
    </div>
  `;
}

function renderActionCircles(dirty, isEn, actionMode = 'winui-rect') {
  if (actionMode === 'winui-rect') {
    return `
      <div class="compute-rect-actions">
        <span class="compute-inline-status" id="computeInlineNotice" aria-live="polite"></span>
        <button class="winui-btn-secondary" id="computeRevertBtn" ${dirty ? '' : 'disabled'} type="button">
          ${t('撤销')}
        </button>
        <button class="winui-btn-accent" id="computeApplyBtn" ${dirty ? '' : 'disabled'} type="button">
          ${t('应用')}
        </button>
      </div>
    `;
  }
  if (actionMode === 'dirty-bar') {
    return `
      <div class="compute-dirty-bar ${dirty ? 'is-dirty' : ''}" id="computeDirtyBar">
        <span class="compute-dirty-text">${t('有未保存的更改')}</span>
        <div class="compute-dirty-btns">
          <button class="winui-btn-secondary" id="computeRevertBtn" ${dirty ? '' : 'disabled'} type="button">
            ${t('撤销')}
          </button>
          <button class="winui-btn-accent" id="computeApplyBtn" ${dirty ? '' : 'disabled'} type="button">
            ${t('应用')}
          </button>
        </div>
      </div>
    `;
  }
  return `
    <div class="settings-round-actions">
      <button class="settings-action-circle" id="computeRevertBtn" ${dirty ? '' : 'disabled'} title="${t('撤销本页修改')}" type="button">
        <span class="fi" style="font-size:20px;">&#xE7A7;</span>
      </button>
      <button class="settings-action-circle primary" id="computeApplyBtn" ${dirty ? '' : 'disabled'} title="${t('应用本页修改')}" type="button">
        <span class="fi" style="font-size:24px;">&#xE73E;</span>
      </button>
    </div>
  `;
}

function renderOriginalVariant(store, vm, isEn, isSaving = false, vmDetail = null, isRootScheduler = false) {
  const cards = KEYS.map((key) => {
    const m = FIELD_META[key];
    const val = store.draft[key];
    const lock = resolveComputeFieldLock(key, vm, vmDetail, isRootScheduler);
    const disabled = lock.disabled || isSaving;
    const titleAttr = lock.reason ? `title="${escapeComputeHtml(lock.reason)}"` : '';
    return `
      <div class="proc-field-card kind-editor ${disabled ? 'is-disabled' : ''}" data-compute-card="${key}" ${titleAttr}>
        ${renderLabelHtml(key, isEn, lock.reason, lock.tone)}
        <div class="proc-stepper-row">
          <input type="text" class="proc-stepper-input" data-compute-input="${key}" value="${val}" ${disabled ? 'disabled' : ''} />
          <button class="proc-stepper-btn" data-compute-step="${key}" data-dir="-1" ${disabled || val <= m.min ? 'disabled' : ''} type="button">
            <span class="fi" style="font-size:16px;">&#xE738;</span>
          </button>
          <button class="proc-stepper-btn" data-compute-step="${key}" data-dir="1" ${disabled || val >= m.max ? 'disabled' : ''} type="button">
            <span class="fi" style="font-size:16px;">&#xE710;</span>
          </button>
        </div>
      </div>
    `;
  }).join('');

  return `
    <div class="proc-group-stack">
      <div class="settings-field-panel compute-grid-responsive">${cards}</div>
    </div>
  `;
}

function renderEnergyGridVariant(store, flags, vm, isEn, variant, thumbStyle, actionMode, isSaving = false, vmDetail = null, isRootScheduler = false) {
  const topRight = Boolean(flags.valTopRight);

  const cards = KEYS.map((key) => {
    const m = FIELD_META[key];
    const val = store.draft[key];
    const isDirty = val !== store.saved[key];
    const lock = resolveComputeFieldLock(key, vm, vmDetail, isRootScheduler);
    const disabled = lock.disabled || isSaving;
    const titleAttr = lock.reason ? `title="${escapeComputeHtml(lock.reason)}"` : '';

    const valInputHtml = `
      <div class="energy-val-group">
        ${
          flags.showSteppers
            ? `<button class="energy-step-btn" data-compute-step="${key}" data-dir="-1" ${disabled || val <= m.min ? 'disabled' : ''} type="button">
                 <span class="fi" style="font-size:13px;">&#xE738;</span>
               </button>`
            : ''
        }
        <div class="energy-val-inline">
          <input
            type="text"
            class="energy-num-input ${topRight ? 'compact-num' : ''}"
            data-compute-input="${key}"
            value="${val}"
            style="width:${Math.max(1.5, String(val).length + 0.4)}ch;"
            ${disabled ? 'disabled' : ''}
          />
          ${m.unit ? `<span class="energy-num-unit">${m.unit}</span>` : ''}
        </div>
        ${
          flags.showSteppers
            ? `<button class="energy-step-btn" data-compute-step="${key}" data-dir="1" ${disabled || val >= m.max ? 'disabled' : ''} type="button">
                 <span class="fi" style="font-size:13px;">&#xE710;</span>
               </button>`
            : ''
        }
      </div>
    `;

    const equivHtml = flags.showEquivalent
      ? `<div class="energy-equiv-text" data-compute-equiv="${key}">${formatComputeHint(key, store.draft, isEn, false)}</div>`
      : '';

    if (topRight) {
      return `
        <div class="energy-card compact-head-mode ${isDirty ? 'is-dirty' : ''} ${disabled ? 'is-disabled' : ''}" data-compute-card="${key}" ${titleAttr}>
          <div class="energy-card-head">
            ${renderLabelHtml(key, isEn, lock.reason, lock.tone)}
            ${valInputHtml}
          </div>
          ${renderCustomEnergyBarHtml(key, store.draft, disabled, variant, flags, thumbStyle, isEn)}
          ${equivHtml}
        </div>
      `;
    }

    return `
      <div class="energy-card standard-mode ${isDirty ? 'is-dirty' : ''} ${disabled ? 'is-disabled' : ''}" data-compute-card="${key}" ${titleAttr}>
        <div class="energy-title-row">
          ${renderLabelHtml(key, isEn, lock.reason, lock.tone)}
        </div>
        <div class="energy-mid-val">${valInputHtml}</div>
        ${renderCustomEnergyBarHtml(key, store.draft, disabled, variant, flags, thumbStyle, isEn)}
        ${equivHtml}
      </div>
    `;
  }).join('');

  return `
    <div class="energy-stack">
      <div class="settings-field-panel compute-grid-responsive">${cards}</div>
    </div>
  `;
}

function patchLiveIndicators(host, store, isEn, hittingKey = null, isSaving = false) {
  const dirty = KEYS.some((k) => store.draft[k] !== store.saved[k]);
  const revertBtn = (typeof document !== 'undefined' ? document.getElementById('computeRevertBtn') : null) || host.querySelector('#computeRevertBtn');
  const applyBtn = (typeof document !== 'undefined' ? document.getElementById('computeApplyBtn') : null) || host.querySelector('#computeApplyBtn');
  const invalid = Boolean(host.querySelector('[data-compute-input][aria-invalid="true"]'));
  if (revertBtn) revertBtn.disabled = (!dirty && !invalid) || isSaving;
  if (applyBtn) applyBtn.disabled = invalid || !dirty || isSaving;
  const dirtyBar = host.querySelector('#computeDirtyBar');
  if (dirtyBar) dirtyBar.classList.toggle('is-dirty', dirty);

  for (const key of KEYS) {
    const card = host.querySelector(`[data-compute-card="${key}"]`);
    if (card) card.classList.toggle('is-dirty', store.draft[key] !== store.saved[key]);
    const equivEl = host.querySelector(`[data-compute-equiv="${key}"]`);
    if (equivEl) equivEl.textContent = formatComputeHint(key, store.draft, isEn, false);
    const tipEl = host.querySelector(`[data-compute-tooltip="${key}"]`);
    if (tipEl) tipEl.textContent = formatComputeHint(key, store.draft, isEn, true, hittingKey === key);
    const markerEl = host.querySelector(`[data-compute-constraint="${key}"]`);
    if (markerEl) {
      const constraint = getCoupledConstraint(key, store.draft);
      if (constraint) {
        markerEl.style.display = 'block';
        markerEl.style.left = `calc(var(--thumb-w, 12px) / 2 + ${constraint.ratio.toFixed(4)} * (100% - var(--thumb-w, 12px)) - 1px)`;
      } else {
        markerEl.style.display = 'none';
      }
    }
  }

  // [M3-06] WinUI 3 subnav items never render an unsaved blue dot.
  if (typeof document !== 'undefined' && typeof document.querySelector === 'function') {
    document.querySelector('#vmSettingsSubnav [data-subnav-id="0"] .subnav-dirty-dot')?.remove();
  }
}

export function renderComputeSection(host, opts) {
  const { state, vm, vmDetail = null, runningScheduler = null, getVm, processorFields, onApplied, showNotice, onLayoutNeeded, setPageTabsTrailingAction } = opts;
  const isRootScheduler = String(runningScheduler || '').toLowerCase() === 'root';
  HOST_THREADS = Math.max(1, Number(state?.hostLogicalCores || 12), Number(vm?.cores || 1));
  FIELD_META.Count.max = HOST_THREADS;
  const store = getVmStore(state, vm);
  const variant = state.computeVariant || 'energy-fader';
  const flags = state.computeFlags || {
    jumboSize: false,
    valTopRight: true,
    showSteppers: false,
    showEquivalent: false,
    dragTooltip: true,
    weightPresetMode: false
  };
  const isEn = isEnglish();
  const targetVmId = vm?.id || '';
  const isSaving = Boolean(targetVmId && state?.computeSavingByVm?.[targetVmId]);

  const thumbStyle = state.computeThumbStyle || 'slim-bar';
  const actionMode = state.computeActionMode || 'winui-rect';
  const dirty = KEYS.some((k) => store.draft[k] !== store.saved[k]);

  if (variant === 'original') {
    host.innerHTML = renderOriginalVariant(store, vm, isEn, isSaving, vmDetail, isRootScheduler);
  } else {
    host.innerHTML = renderEnergyGridVariant(store, flags, vm, isEn, variant, thumbStyle, actionMode, isSaving, vmDetail, isRootScheduler);
  }

  if (typeof setPageTabsTrailingAction === 'function') {
    setPageTabsTrailingAction(
      `<button class="winui-btn" id="computeRevertBtn" ${dirty && !isSaving ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="computeApplyBtn" ${dirty && !isSaving ? '' : 'disabled'} type="button">${t('应用')}</button>`,
      null
    );
  }

  // Bind custom WinUI3-style Energy Bar + Rectangular Thumb pointer drag
  host.querySelectorAll('[data-custom-slider]').forEach((sliderEl) => {
    const key = sliderEl.getAttribute('data-custom-slider');
    const disabled = resolveComputeFieldLock(key, vm, vmDetail, isRootScheduler).disabled || isSaving;
    if (disabled) return;

    const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
    let dragging = false;
    let grabOffsetPx = 0;

    const updateFromClientX = (clientX) => {
      const rect = sliderEl.getBoundingClientRect();
      const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
      const usableW = Math.max(1, rect.width - thumbW);
      const x = clientX - rect.left - grabOffsetPx;
      const rawRatio = Math.max(0, Math.min(1, x / usableW));
      const rawVal = ratioToValue(key, rawRatio);
      let nextVal = rawVal;
      let hitting = false;
      if (key === 'Reservation' && nextVal > store.draft.Limit) {
        nextVal = store.draft.Limit;
        hitting = true;
      }
      if (key === 'Limit' && nextVal < store.draft.Reservation) {
        nextVal = store.draft.Reservation;
        hitting = true;
      }
      const snappedRatio = valueToRatio(key, nextVal);

      store.draft[key] = nextVal;
      sliderEl.style.setProperty('--energy-ratio', snappedRatio.toFixed(4));
      sliderEl.setAttribute('aria-valuenow', String(nextVal));

      const inp = host.querySelector(`[data-compute-input="${key}"]`);
      if (inp) {
        if (key === 'Reservation' || key === 'Limit') markInvalidPercent(inp, false);
        inp.value = String(nextVal);
        if (!inp.classList.contains('proc-stepper-input')) {
          inp.style.width = `${Math.max(1.5, String(nextVal).length + 0.4)}ch`;
        }
      }
      patchLiveIndicators(host, store, isEn, hitting ? key : null, Boolean(targetVmId && state?.computeSavingByVm?.[targetVmId]));
    };

    sliderEl.addEventListener('pointerdown', (e) => {
      if (e.button !== 0) return;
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
      patchLiveIndicators(host, store, isEn, null, Boolean(targetVmId && state?.computeSavingByVm?.[targetVmId]));
    };
    sliderEl.addEventListener('pointerup', endDrag);
    sliderEl.addEventListener('pointercancel', endDrag);
  });

  // Direct numeric typing
  host.querySelectorAll('[data-compute-input]').forEach((inp) => {
    inp.addEventListener('input', () => {
      const key = inp.getAttribute('data-compute-input');
      if (resolveComputeFieldLock(key, vm, vmDetail, isRootScheduler).disabled || state?.computeSavingByVm?.[targetVmId]) return;
      const m = FIELD_META[key];
      if (!inp.classList.contains('proc-stepper-input')) {
        inp.style.width = `${Math.max(1.5, (inp.value || '').length + 0.4)}ch`;
      }
      const percent = key === 'Reservation' || key === 'Limit';
      const parsed = percent ? parseCpuPercent(inp.value) : parseInt(inp.value.trim(), 10);
      if (percent) {
        markInvalidPercent(inp, Number.isNaN(parsed));
        if (Number.isNaN(parsed)) {
          store.draft[key] = store.saved[key];
          patchLiveIndicators(host, store, isEn);
          return;
        }
      }
      if (Number.isNaN(parsed)) return;
      const clamped = Math.max(m.min, Math.min(m.max, parsed));
      store.draft[key] = clamped;
      const sliderEl = host.querySelector(`[data-custom-slider="${key}"]`);
      if (sliderEl) {
        sliderEl.style.setProperty('--energy-ratio', valueToRatio(key, clamped).toFixed(4));
      }
      patchLiveIndicators(host, store, isEn, null, Boolean(targetVmId && state?.computeSavingByVm?.[targetVmId]));
    });
    inp.addEventListener('blur', () => {
      const key = inp.getAttribute('data-compute-input');
      if (resolveComputeFieldLock(key, vm, vmDetail, isRootScheduler).disabled || state?.computeSavingByVm?.[targetVmId]) return;
      const m = FIELD_META[key];
      if (key === 'Reservation' || key === 'Limit') return;
      store.draft[key] = clampInt(inp.value, m.min, m.max, store.draft[key]);
      renderComputeSection(host, opts);
    });
  });

  // Weight tier buttons (when weightPresetMode is enabled)
  host.querySelectorAll('[data-weight-tier]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (btn.disabled || resolveComputeFieldLock('RelativeWeight', vm, vmDetail, isRootScheduler).disabled || state?.computeSavingByVm?.[targetVmId]) return;
      const nextVal = Number(btn.getAttribute('data-weight-tier'));
      if (Number.isNaN(nextVal)) return;
      store.draft.RelativeWeight = nextVal;
      renderComputeSection(host, opts);
    });
  });

  // Stepper (- / +)
  host.querySelectorAll('[data-compute-step]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const key = btn.getAttribute('data-compute-step');
      const dir = Number(btn.getAttribute('data-dir'));
      const m = FIELD_META[key];
      if (btn.disabled || resolveComputeFieldLock(key, vm, vmDetail, isRootScheduler).disabled || state?.computeSavingByVm?.[targetVmId]) return;
      const step = key === 'RelativeWeight' ? 25 : key === 'Count' ? 1 : 5;
      const effectiveStep = variant === 'original' ? 1 : step;
      const stepped = store.draft[key] + dir * effectiveStep;
      let nextStepVal = key === 'Reservation' || key === 'Limit'
        ? Math.max(m.min, Math.min(m.max, Number(stepped.toFixed(3))))
        : clampInt(stepped, m.min, m.max, store.draft[key]);
      if (key === 'Reservation' && nextStepVal > store.draft.Limit) nextStepVal = store.draft.Limit;
      if (key === 'Limit' && nextStepVal < store.draft.Reservation) nextStepVal = store.draft.Reservation;
      store.draft[key] = nextStepVal;
      renderComputeSection(host, opts);
    });
  });

  const getBtn = (id) => (typeof document !== 'undefined' ? document.getElementById(id) : null) || host.querySelector(`#${id}`);

  getBtn('computeRevertBtn')?.addEventListener('click', () => {
    if (state?.computeSavingByVm?.[targetVmId]) return;
    store.draft = { ...store.saved };
    renderComputeSection(host, opts);
  });

  const applyBtnEl = getBtn('computeApplyBtn');
  applyBtnEl?.addEventListener('click', () => {
    if (applyBtnEl.disabled || (targetVmId && state?.computeSavingByVm?.[targetVmId])) return;
    if (store.draft.Count !== store.saved.Count && !isVmPoweredOff(vm)) {
      showNotice?.(t('请先关闭虚拟机，再更改 CPU 核心数'), 'warning');
      return;
    }
    const changedKeys = KEYS.filter((k) => store.draft[k] !== store.saved[k]);
    if (changedKeys.length === 0) return;
    const hasRuntimeChange = changedKeys.some((k) => FIELD_META[k]?.runtime);
    if (hasRuntimeChange && !isVmPoweredOffOrRunning(vm)) {
      showNotice?.(t('虚拟机处于关机或运行状态时才能修改此项'), 'warning');
      return;
    }
    if (store.draft.Reservation > store.draft.Limit) {
      showNotice?.(tf('CPU 预留比例（{0}%）不能超过上限（{1}%）', store.draft.Reservation, store.draft.Limit), 'warning');
      return;
    }

    const prevSaved = { ...store.saved };
    const prevDraft = { ...store.draft };
    const prevCores = vm.cores;
    const prevFieldValues = Array.isArray(processorFields)
      ? processorFields.map((f) => ({ field: f, value: f.value, savedValue: f.savedValue }))
      : [];
    const nextValues = { ...store.draft };
    const isStillActiveVm = () => {
      if (typeof getVm === 'function' && getVm()?.id !== targetVmId) return false;
      if (state.selectedVmId && targetVmId && state.selectedVmId !== targetVmId) return false;
      return true;
    };
    const rollback = () => {
      const vmStore = (targetVmId && state.computeByVm?.[targetVmId]) || store;
      vmStore.saved = { ...prevSaved };
      vmStore.draft = { ...prevDraft };
      vm.cores = prevCores;
      if (isStillActiveVm()) {
        for (const entry of prevFieldValues) {
          entry.field.value = entry.value;
          entry.field.savedValue = entry.savedValue;
        }
        renderComputeSection(host, opts);
      }
    };

    const savingMap = (state.computeSavingByVm ||= {});
    if (targetVmId) savingMap[targetVmId] = true;
    applyBtnEl.disabled = true;
    const revEl = getBtn('computeRevertBtn');
    if (revEl) revEl.disabled = true;

    store.saved = { ...nextValues };
    vm.cores = nextValues.Count;
    if (Array.isArray(processorFields)) {
      for (const f of processorFields) {
        if (f.id in nextValues) {
          f.value = String(nextValues[f.id]);
          f.savedValue = String(nextValues[f.id]);
        }
      }
    }

    let res = null;
    try {
      res = onApplied ? onApplied({ ...nextValues }, vm, changedKeys) : null;
    } catch (syncErr) {
      if (targetVmId) delete savingMap[targetVmId];
      rollback();
      if (!syncErr?._noticeShown) {
        showNotice?.(syncErr || t('保存 CPU 设置失败'), 'error');
      }
      return;
    }

    if (res && typeof res.then === 'function') {
      if (isStillActiveVm()) {
        renderComputeSection(host, opts);
      }
      res.then(
        () => {
          if (targetVmId) delete savingMap[targetVmId];
          const vmStore = (targetVmId && state.computeByVm?.[targetVmId]) || store;
          vmStore.saved = { ...nextValues };
          vm.cores = nextValues.Count;
          if (isStillActiveVm()) {
            for (const entry of prevFieldValues) {
              if (entry.field.id in nextValues) {
                entry.field.value = String(nextValues[entry.field.id]);
                entry.field.savedValue = String(nextValues[entry.field.id]);
              }
            }
            renderComputeSection(host, opts);
          }
        },
        (err) => {
          if (targetVmId) delete savingMap[targetVmId];
          rollback();
          if (!err?._noticeShown) {
            showNotice?.(err || t('保存 CPU 设置失败'), 'error');
          }
        }
      );
      return;
    }

    if (targetVmId) delete savingMap[targetVmId];
    renderComputeSection(host, opts);
    showNotice?.(t('已应用'));
  });

  patchLiveIndicators(host, store, isEn, null, isSaving);
  if (onLayoutNeeded && typeof requestAnimationFrame === 'function') requestAnimationFrame(onLayoutNeeded);
}
