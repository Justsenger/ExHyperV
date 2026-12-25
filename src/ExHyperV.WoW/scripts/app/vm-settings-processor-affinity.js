import { t, tf } from '../i18n.js';
import { PROCESSOR_SECTIONS } from '../ui-design-data.js';

export function renderProcessorAffinity({ appCtx, host, sec }) {
  const curVm = appCtx.getVm();
  if (!appCtx.state.savedAffinityMask) appCtx.state.savedAffinityMask = new Set(appCtx.state.affinityMask);
  const liveAffProcs = appCtx.serverAdapter.isLive ? appCtx.serverAdapter.state.liveHostSnapshot?.affinityProcs : null;
  const totalCores =
    Array.isArray(liveAffProcs) && liveAffProcs.length > 0
      ? liveAffProcs.length
      : Math.max(1, appCtx.state.hostLogicalCores || 12);
  const splitIdx = Math.ceil(totalCores / 2);
  const isAffinityDirty = () => {
    if (appCtx.state.affinityMask.size !== appCtx.state.savedAffinityMask.size) return true;
    for (const id of appCtx.state.affinityMask) {
      if (!appCtx.state.savedAffinityMask.has(id)) return true;
    }
    return false;
  };
  const formatAffinityStatus = () => {
    const count = appCtx.state.affinityMask.size;
    return count === 0 ? t('自由调度') : tf('已绑定 {0} / {1}', count, totalCores);
  };

  const reselectionRequired = Boolean(appCtx.serverAdapter.isLive && curVm?.id && appCtx.state.affinityReselectByVm?.[curVm.id]);
  const coreMeta =
    Array.isArray(liveAffProcs) && liveAffProcs.length > 0
      ? liveAffProcs.map((p, idx) => {
          const ct = String(p.coreType ?? p.CoreType ?? '').toLowerCase();
          const type = ct === 'efficient' || ct === '2' ? 'eff' : (ct === 'performance' || ct === '1' ? 'perf' : 'unknown');
          return {
            index: Number.isFinite(p.index) ? p.index : idx,
            socket: p.socket ?? p.package ?? p.Socket ?? p.PackageIndex ?? 0,
            core: p.physicalCore ?? p.core ?? p.CoreIndex ?? idx,
            numa: p.numaNode ?? p.numa ?? p.NumaNode ?? 0,
            type
          };
        })
      : Array.from({ length: totalCores }, (_, i) => ({
          index: i,
          socket: 0,
          core: i,
          numa: 0,
          type: totalCores >= 8 ? (i < splitIdx ? 'perf' : 'eff') : 'unknown'
        }));
  const perfIndices = coreMeta.filter((c) => c.type === 'perf').map((c) => c.index);
  const effIndices = coreMeta.filter((c) => c.type === 'eff').map((c) => c.index);
  const hasHybridCores = perfIndices.length > 0 && effIndices.length > 0;

  const PERF_BOLT_SVG = `<svg viewBox="0 0 16 16" width="13" height="13" fill="currentColor" stroke="rgba(0,0,0,0.35)" stroke-width="1" stroke-linejoin="round" aria-hidden="true"><path d="M9.5 1.5L3.8 8.8h3.7L6.5 14.5l5.7-7.3H8.5l1-5.7z"/></svg>`;
  const EFF_LEAF_SVG = `<svg viewBox="0 0 24 24" width="13" height="13" fill="currentColor" stroke="rgba(0,0,0,0.35)" stroke-width="1" stroke-linejoin="round" aria-hidden="true"><path d="M17 8C8 10 5.9 16.17 3.82 21.34l1.89.66.95-2.3c.48.17.98.3 1.34.3C19 20 22 3 22 3c-1 2-8 2.25-13 3.25S2 11.5 2 13.5s1.75 3.75 1.75 3.75C7 8 17 8 17 8z"/></svg>`;

  const tiles = coreMeta.map(({ index: i, socket, core, numa, type }) => {
    const checked = appCtx.state.affinityMask.has(i);
    const badgeIcon = type === 'perf' ? PERF_BOLT_SVG : type === 'eff' ? EFF_LEAF_SVG : '';
    const badgeClass = type === 'perf' ? 'perf' : type === 'eff' ? 'eff' : '';
    const typeSuffix = type === 'perf' ? `，${t('性能核')}` : type === 'eff' ? `，${t('能效核')}` : '';
    const tileTip = `${tf('逻辑 CPU {0}，插槽 {1}，物理核心 {2}，NUMA 节点 {3}', i, socket, core, numa)}${typeSuffix}`;
    return `
      <div class="cpu-affinity-tile ${checked ? 'selected' : ''}" data-core-idx="${i}" title="${appCtx.escapeHtmlText(tileTip)}">
        ${badgeIcon ? `<span class="cpu-affinity-badge ${badgeClass}">${badgeIcon}</span>` : ''}
        <span class="cpu-affinity-num">${i}</span>
      </div>
    `;
  });
  const hybridQuickHtml = hasHybridCores
    ? `
      <button class="cpu-affinity-quick-btn" data-affinity-quick="perf" type="button">${t('仅 P 核')}</button>
      <button class="cpu-affinity-quick-btn" data-affinity-quick="eff" type="button">${t('仅 E 核')}</button>
    `
    : '';
  const dirty = isAffinityDirty();
  host.innerHTML = `
    <div class="cpu-affinity-view">
      <div class="cpu-affinity-heading">
        <div class="cpu-affinity-status-group">
          <span class="cpu-affinity-model" id="affinityStatusText">${appCtx.escapeHtmlText(formatAffinityStatus())}</span>
          <button class="setting-info-btn" data-info-desc="${appCtx.escapeHtmlText(t(sec.desc))}" title="${appCtx.escapeHtmlText(t(sec.desc))}">
            <span class="fi" style="font-size:15px;">&#xE946;</span>
          </button>
        </div>
        <div class="cpu-affinity-quick-group">
          <button class="cpu-affinity-quick-btn" data-affinity-quick="all" type="button">${t('全选')}</button>
          <button class="cpu-affinity-quick-btn" data-affinity-quick="clear" type="button">${t('清空')}</button>
          ${hybridQuickHtml}
        </div>
      </div>
      ${reselectionRequired ? `<div class="winui-floating-banner is-inline is-info" role="status" style="margin-bottom:8px;"><span class="winui-floating-banner-badge is-info"><span class="fi">&#xE946;</span></span><span>${appCtx.escapeHtmlText(t('已保存的绑核记录与当前设备不匹配，请重新选核，或清空后点应用解除绑定'))}</span></div>` : ''}
      <div class="cpu-affinity-grid" id="affinityGrid">${tiles.join('')}</div>
    </div>
  `;
  appCtx.setPageTabsTrailingAction(
    `<button class="winui-btn" id="affinityRevertBtn" ${dirty ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="affinityApplyBtn" ${dirty && !reselectionRequired ? '' : 'disabled'} type="button">${t('应用')}</button>`,
    null
  );

  let affinityUserEdited = false;
  const syncAffinityDom = () => {
    host.querySelectorAll('[data-core-idx]').forEach((el) => {
      const idx = Number(el.getAttribute('data-core-idx'));
      el.classList.toggle('selected', appCtx.state.affinityMask.has(idx));
    });
    const isPerfOnly =
      perfIndices.length > 0 &&
      appCtx.state.affinityMask.size === perfIndices.length &&
      perfIndices.every((i) => appCtx.state.affinityMask.has(i));
    const isEffOnly =
      effIndices.length > 0 &&
      appCtx.state.affinityMask.size === effIndices.length &&
      effIndices.every((i) => appCtx.state.affinityMask.has(i));
    host.querySelector('[data-affinity-quick="perf"]')?.classList.toggle('active', isPerfOnly);
    host.querySelector('[data-affinity-quick="eff"]')?.classList.toggle('active', isEffOnly);
    const statusEl = host.querySelector('#affinityStatusText');
    if (statusEl) statusEl.textContent = formatAffinityStatus();
    const isDirty = isAffinityDirty();
    const affSaving = Boolean(curVm?.id && appCtx.state._affSavingByVm?.[curVm.id]);
    const revBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('affinityRevertBtn'));
    const appBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('affinityApplyBtn'));
    if (revBtn) revBtn.disabled = !isDirty || affSaving;
    if (appBtn) appBtn.disabled = affSaving || (reselectionRequired ? !affinityUserEdited : !isDirty);
  };

  const toggleTile = (idx) => {
    affinityUserEdited = true;
    if (appCtx.state.affinityMask.has(idx)) appCtx.state.affinityMask.delete(idx);
    else appCtx.state.affinityMask.add(idx);
    syncAffinityDom();
  };

  // WinUI 3 drag-to-toggle per entered tile (BeginSelection / MoveSelection / EndSelection)
  const gridEl = host.querySelector('#affinityGrid');
  if (gridEl) {
    let dragging = false;
    let lastToggledIdx = null;
    gridEl.addEventListener('pointerdown', (e) => {
      if (e.button !== 0) return;
      const tile = e.target.closest('[data-core-idx]');
      if (!tile) return;
      e.preventDefault();
      dragging = true;
      const idx = Number(tile.getAttribute('data-core-idx'));
      lastToggledIdx = idx;
      toggleTile(idx);
      gridEl.setPointerCapture(e.pointerId);
    });
    gridEl.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      const hit = document.elementFromPoint(e.clientX, e.clientY)?.closest('[data-core-idx]');
      if (!hit || !gridEl.contains(hit)) return;
      const idx = Number(hit.getAttribute('data-core-idx'));
      if (idx !== lastToggledIdx) {
        lastToggledIdx = idx;
        toggleTile(idx);
      }
    });
    const endDrag = (e) => {
      if (!dragging) return;
      dragging = false;
      lastToggledIdx = null;
      try {
        gridEl.releasePointerCapture(e.pointerId);
      } catch {}
    };
    gridEl.addEventListener('pointerup', endDrag);
    gridEl.addEventListener('pointercancel', endDrag);
  }

  host.querySelectorAll('[data-affinity-quick]').forEach((btn) => {
    btn.addEventListener('click', () => {
      affinityUserEdited = true;
      const mode = btn.getAttribute('data-affinity-quick');
      if (mode === 'all') appCtx.state.affinityMask = new Set(coreMeta.map((c) => c.index));
      else if (mode === 'clear') appCtx.state.affinityMask = new Set();
      else if (mode === 'perf') appCtx.state.affinityMask = new Set(perfIndices);
      else if (mode === 'eff') appCtx.state.affinityMask = new Set(effIndices);
      syncAffinityDom();
    });
  });

  document.getElementById('affinityRevertBtn')?.addEventListener('click', () => {
    affinityUserEdited = false;
    appCtx.state.affinityMask = new Set(appCtx.state.savedAffinityMask);
    syncAffinityDom();
  });
  document.getElementById('affinityApplyBtn')?.addEventListener('click', () => {
    const targetVmId = curVm && !curVm._empty ? curVm.id : '';
    const savingMap = (appCtx.state._affSavingByVm ||= {});
    if (targetVmId && savingMap[targetVmId]) return;
    const prevSavedMask = new Set(appCtx.state.savedAffinityMask);
    const prevDraftMask = new Set(appCtx.state.affinityMask);
    const nextArr = Array.from(prevDraftMask).sort((a, b) => a - b);
    appCtx.state.savedAffinityMask = new Set(prevDraftMask);
    affinityUserEdited = false;
    const isStillOnAffinity = () =>
      (!targetVmId || appCtx.getVm()?.id === targetVmId) &&
      appCtx.state.navTarget === 'vm' &&
      appCtx.state.activeTabKey === 'processor' &&
      PROCESSOR_SECTIONS[appCtx.state.processorSectionIdx]?.kind === 'affinity';
    if (appCtx.serverAdapter.isLive && targetVmId) {
      savingMap[targetVmId] = true;
      syncAffinityDom();
      const endWrite = appCtx.beginVmWrite?.(targetVmId);
      Promise.resolve()
        .then(() => appCtx.serverAdapter.saveCpuAffinity(targetVmId, nextArr))
        .then(() => {
          if (appCtx.state.affinityReselectByVm) appCtx.state.affinityReselectByVm[targetVmId] = false;
          appCtx.showNotice(t('已应用'));
        })
        .catch((err) => {
          if (appCtx.getVm()?.id === targetVmId) {
            appCtx.state.savedAffinityMask = prevSavedMask;
            appCtx.state.affinityMask = new Set(prevDraftMask);
            affinityUserEdited = true;
          }
          appCtx.showNotice(err, 'error', { fallback: t('保存核心绑定失败') });
        })
        .finally(() => {
          delete savingMap[targetVmId];
          endWrite?.();
          if (isStillOnAffinity()) syncAffinityDom();
        });
      return;
    }
    syncAffinityDom();
    appCtx.showNotice(t('已应用'));
  });
  syncAffinityDom();
  return;
}
