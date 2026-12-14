import { t } from '../i18n.js';

// Measure the complete list (including the add row, gaps and bottom padding) in one layout.
export function fitAttachedDevices(host, rows) {
  if (!rows.length) return;
  function setOpen(row, open) {
    const { card, details, chevron } = row;
    card.classList.toggle('is-expanded', open);
    details.hidden = !open;
    chevron.title = open ? t('折叠') : t('展开');
    chevron.setAttribute('aria-label', chevron.title);
    chevron.setAttribute('aria-expanded', String(open));
    chevron.firstElementChild.textContent = open ? '\uE70E' : '\uE70D';
  }
  for (const row of rows) {
    row.head.addEventListener('click', event => {
      if (!row.chevron.contains(event.target) && (!row.toggleTitle || event.target.closest('.dev-b-actions'))) return;
      row.manual = row.details.hidden;
      row.remember(row.manual);
      setOpen(row, row.manual);
    });
  }
  function fit() {
    if (!host.clientHeight) return;
    for (const { card, details } of rows) {
      card.classList.add('is-expanded');
      details.hidden = false;
    }
    const fits = host.scrollHeight <= host.clientHeight;
    for (const row of rows) setOpen(row, row.manual ?? fits);
  }
  const observer = new ResizeObserver(entries => {
    if (!host.contains(rows[0].card) || !host.isConnected) observer.disconnect();
    else if (entries.some(entry => entry.target === host)) fit();
  });
  observer.observe(host);
  observer.observe(rows[0].card); // Also disconnect when navigating away from this list.
  fit();
}

export function escapeDeviceHtml(text = '') {
  return String(text ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

export function withFreshVmContext(ctx, fallbackVm) {
  const liveVm = typeof ctx?.getVm === 'function' ? ctx.getVm() : null;
  if (!liveVm || liveVm === ctx?.vm) return ctx;
  return { ...ctx, vm: liveVm || fallbackVm };
}

export function renderPivotTrackHtml(tabsInnerHtml, trailingActionsHtml = '', opts = {}) {
  opts.setPageTabsTrailingAction?.('', null);
  const actions = String(trailingActionsHtml || '').trim();
  if (!actions) {
    return `<div class="st-pivot-track" role="tablist">${tabsInnerHtml}</div>`;
  }
  return `
    <div class="st-pivot-track has-actions">
      <div class="st-pivot-tabs" role="tablist">${tabsInnerHtml}</div>
      <div class="st-pivot-actions">${actions}</div>
    </div>
  `;
}

/** Sorts picker candidates with usable items first, preserving original order within each tier. */
export function sortPickerByAvailability(items = [], getTier) {
  return [...items]
    .map((item, idx) => ({ item, idx, tier: getTier(item, idx) }))
    .sort((a, b) => a.tier - b.tier || a.idx - b.idx)
    .map((entry) => entry.item);
}

export function getActiveThemeAttr(host) {
  return (
    host?.closest?.('.winui-window')?.getAttribute('data-theme') ||
    (typeof document !== 'undefined'
      ? document.querySelector?.('.winui-window')?.getAttribute('data-theme') ||
        document.documentElement?.getAttribute('data-theme')
      : '') ||
    'dark'
  );
}

export function renderDeviceStepIconHtml({ skipped = false, done = false, failed = false, active = false } = {}) {
  if (skipped) {
    return '<span class="fi" style="font-size:15px;color:var(--TextFillColorTertiaryBrush);" aria-hidden="true">&#xE738;</span>';
  }
  if (failed) {
    return '<span class="winui-floating-banner-badge dev-step-badge is-error" style="width:18px;height:18px;border-radius:9px;font-size:10px;background:var(--SystemFillColorCriticalBrush);" aria-hidden="true"><span class="fi">&#xE711;</span></span>';
  }
  if (done) {
    return '<span class="winui-floating-banner-badge dev-step-badge is-success" style="width:18px;height:18px;border-radius:9px;font-size:10px;background:var(--SystemFillColorSuccessBrush);" aria-hidden="true"><span class="fi">&#xE73E;</span></span>';
  }
  if (active) {
    return '<span class="dev-spinner" aria-hidden="true"></span>';
  }
  return '<span class="fi" style="font-size:17px;color:var(--TextFillColorTertiaryBrush);" aria-hidden="true">&#xEA3A;</span>';
}

export function formatStorageFileName(pathStr, fallback) {
  if (!pathStr) return fallback;
  const parts = String(pathStr).replace(/\//g, '\\').split('\\').filter(Boolean);
  return parts[parts.length - 1] || fallback;
}

export function getStopIndex(stops, value) {
  const idx = stops.findIndex((s) => s.value === String(value || 'Default'));
  return idx >= 0 ? idx : 0;
}

export function getSteppedStopPos(stops, rawVal) {
  const val = Number(rawVal);
  if (!Number.isFinite(val) || val <= stops[0]) return 0;
  const lastIdx = stops.length - 1;
  if (val >= stops[lastIdx]) return lastIdx;
  for (let i = 0; i < lastIdx; i += 1) {
    const a = stops[i];
    const b = stops[i + 1];
    if (val <= b) return i + (val - a) / Math.max(1, b - a);
  }
  return lastIdx;
}

export function renderEnergySliderTrackHtml({ id, min = 0, max, value, ratio, tooltipText, tooltipId = '', disabled = false }) {
  return `
    <div
      class="winui-energy-slider mode-fader thumb-slim-bar ${disabled ? 'is-disabled' : ''}"
      id="${id}"
      style="--energy-ratio:${Math.max(0, Math.min(1, ratio)).toFixed(4)};"
      role="slider"
      aria-valuemin="${min}"
      aria-valuemax="${max}"
      aria-valuenow="${value}"
      aria-disabled="${disabled}"
      tabindex="${disabled ? -1 : 0}"
    >
      <div class="winui-energy-tooltip" ${tooltipId ? `id="${tooltipId}"` : ''}>${escapeDeviceHtml(tooltipText)}</div>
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
  `;
}

export function bindSteppedEnergySlider(slider, { count, onStep }) {
  if (!slider || count < 2) return;
  const thumbEl = slider.querySelector('.winui-energy-thumb');
  const maxIdx = count - 1;
  let dragging = false;
  let grabOffsetPx = 0;

  const commitIdx = (idx) => {
    const clamped = Math.max(0, Math.min(maxIdx, idx));
    slider.style.setProperty('--energy-ratio', (clamped / maxIdx).toFixed(4));
    slider.setAttribute('aria-valuenow', String(clamped));
    onStep?.(clamped);
  };

  const updateFromClientX = (clientX) => {
    const rect = slider.getBoundingClientRect();
    const thumbW = thumbEl ? thumbEl.offsetWidth : 14;
    const usableW = Math.max(1, rect.width - thumbW);
    const x = clientX - rect.left - grabOffsetPx;
    const r = Math.max(0, Math.min(1, x / usableW));
    commitIdx(Math.round(r * maxIdx));
  };

  slider.addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || slider.classList.contains('is-disabled')) return;
    e.preventDefault();
    slider.focus({ preventScroll: true });
    dragging = true;
    slider.classList.add('is-dragging');
    const thumbRect = thumbEl?.getBoundingClientRect();
    if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
      grabOffsetPx = e.clientX - thumbRect.left;
    } else {
      grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 14) / 2;
      updateFromClientX(e.clientX);
    }
    slider.setPointerCapture(e.pointerId);
  });

  slider.addEventListener('pointermove', (e) => {
    if (!dragging) return;
    updateFromClientX(e.clientX);
  });

  const endDrag = (e) => {
    if (!dragging) return;
    dragging = false;
    slider.classList.remove('is-dragging');
    try {
      slider.releasePointerCapture(e.pointerId);
    } catch {}
  };

  slider.addEventListener('pointerup', endDrag);
  slider.addEventListener('pointercancel', endDrag);

  slider.addEventListener('keydown', (e) => {
    if (slider.classList.contains('is-disabled')) return;
    const cur = Math.round(Number(slider.getAttribute('aria-valuenow')) || 0);
    if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') {
      e.preventDefault();
      commitIdx(cur - 1);
    } else if (e.key === 'ArrowRight' || e.key === 'ArrowUp') {
      e.preventDefault();
      commitIdx(cur + 1);
    }
  });
}

export const ST_PARENT_BADGE_GLYPHS = {
  success: '<span class="fi" aria-hidden="true">&#xE73E;</span>',
  warning: '<span class="fi" aria-hidden="true">&#xF13C;</span>',
  error: '<span class="fi" aria-hidden="true">&#xE711;</span>',
  info: '<span class="fi" aria-hidden="true">&#xE946;</span>'
};

export function renderStorageInlineBannerHtml({ severity = 'info', text, title = '', actionHtml = '' }) {
  const sevCls = severity === 'error' ? '' : `is-${severity}`;
  const badgeGlyph = ST_PARENT_BADGE_GLYPHS[severity] || ST_PARENT_BADGE_GLYPHS.info;
  return `
    <div class="winui-floating-banner is-inline ${sevCls}" role="status">
      <span class="winui-floating-banner-badge">${badgeGlyph}</span>
      <div class="st-pinspect-line" title="${escapeDeviceHtml(title || text)}">
        <span class="st-pinspect-title">${escapeDeviceHtml(text)}</span>
      </div>
      ${actionHtml}
    </div>
  `;
}

/** Releases active VM-scoped GPU/PCIe device workflow sessions and resets transient UI state when switching VMs. */
export function cleanupVmDeviceSessions(state, setPageTabsTrailingAction) {
  if (!state) return;
  if (state.gpuDeployTimer) {
    clearTimeout(state.gpuDeployTimer);
    state.gpuDeployTimer = null;
  }
  if (state.gpuBundleInspectTimer) {
    clearTimeout(state.gpuBundleInspectTimer);
    state.gpuBundleInspectTimer = null;
  }
  if (state.pcieTaskTimer) {
    clearTimeout(state.pcieTaskTimer);
    state.pcieTaskTimer = null;
  }
  const gpuSession = state.gpuLiveSession;
  state.gpuLiveSession = null;
  if (gpuSession && typeof gpuSession.release === 'function') {
    void Promise.resolve(gpuSession.release()).catch(() => {});
  }
  state.gpuMode = 'list';
  state.gpuQuotaTargetKey = '';
  state.gpuQuotaDraft = null;
  state.gpuQuotaDraftVmId = '';
  state.gpuQuotaDraftAdapterKey = '';
  state.gpuSelectQuotaActiveKey = '';
  state.gpuDeployQuotaContext = null;
  state.gpuDeployQuotaNotice = null;
  state.gpuDeployTargetOs = null;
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

  const pcieSession = state.pcieProgress?.liveSession;
  if (pcieSession && typeof pcieSession.release === 'function') {
    void Promise.resolve(pcieSession.release()).catch(() => {});
  }
  state.pcieMode = 'list';
  state.pcieProgress = null;
  state.pcieSelectedHostIds = [];
  if (typeof setPageTabsTrailingAction === 'function') {
    setPageTabsTrailingAction('', null);
  }
}
