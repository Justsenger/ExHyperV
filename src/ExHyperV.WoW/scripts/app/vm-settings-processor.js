/* VM processor, ISA capability, and CPU affinity settings view. */
import { PROCESSOR_SECTIONS, formatVmSummaryConfigText } from '../ui-design-data.js';
import { isEnglish, t, tf } from '../i18n.js';
import { isVmVersionBelow } from '../vm-state.js';
import { getVmFieldCondition } from '../vm-conditions.js';

export function createVmSettingsProcessor(appCtx) {
  // Tab 1: 处理器 (VmProcessorSettingsView.cs + VmCpuAffinitySettingsView.cs)
  function renderProcessorSection(host, sec, renderToken = appCtx.settingsRenderToken) {
    if (sec === PROCESSOR_SECTIONS[0]) {
      const vm = appCtx.getVm();
      appCtx.runLazyHostRender(
        host,
        renderToken,
        appCtx.computeMod,
        appCtx.loadComputeMod,
        (mod) => {
          mod.renderComputeSection(host, {
            state: appCtx.state,
            vm,
            getVm: appCtx.getVm,
            vmDetail: vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null,
            processorFields: sec.fields,
            onApplied: (saved, targetVm, changedKeys) => {
              const effectiveVm = targetVm || vm;
              const targetId = effectiveVm && !effectiveVm._empty ? effectiveVm.id : '';
              if (appCtx.serverAdapter.isLive && targetId) {
                const dirtyProps = Array.isArray(changedKeys) && changedKeys.length > 0
                  ? changedKeys
                  : ['Count', 'Reservation', 'Limit', 'RelativeWeight'];
                const endWrite = appCtx.beginVmWrite?.(targetId);
                return Promise.resolve()
                  .then(() => appCtx.serverAdapter.saveProcessorSettings(targetId, saved, dirtyProps))
                  .then(() => {
                    effectiveVm.configText = formatVmSummaryConfigText(effectiveVm);
                    appCtx.renderVmList();
                    appCtx.renderDashboardSummary();
                    appCtx.showNotice(t('已应用'));
                  })
                  .catch((err) => {
                    appCtx.showNotice(err, 'error', { fallback: t('保存处理器配置失败') });
                    try { if (err && typeof err === 'object') err._noticeShown = true; } catch {}
                    throw err;
                  })
                  .finally(() => {
                    endWrite?.();
                  });
              }
              if (effectiveVm) effectiveVm.configText = formatVmSummaryConfigText(effectiveVm);
              appCtx.renderVmList();
              appCtx.renderDashboardSummary();
            },
            showNotice: appCtx.showNotice,
            onLayoutNeeded: appCtx.layoutDynamicGrids,
            setPageTabsTrailingAction: appCtx.setPageTabsTrailingAction
          });
        },
        true
      );
      return;
    }

    // Section 2: 核心绑定 (VmCpuAffinitySettingsView.cs lines 16-295)
    if (sec.kind === 'affinity') {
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
          <div class="cpu-affinity-tile ${checked ? 'selected' : ''}" data-core-idx="${i}" title="${tileTip}">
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
              <span class="cpu-affinity-model" id="affinityStatusText">${formatAffinityStatus()}</span>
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
        const revBtn = document.getElementById('affinityRevertBtn');
        const appBtn = document.getElementById('affinityApplyBtn');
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

    // Section 3: 指令集能力 (Candidates A / B / C / Original)
    if (sec === PROCESSOR_SECTIONS[2] && appCtx.state.isaVariant !== 'original-5cards') {
      const vm = appCtx.getVm();
      const hostCpuModel = appCtx.serverAdapter.isLive
        ? appCtx.state.hostCpuModel || 'CPU'
        : appCtx.state.hostCpuModel ||
          PROCESSOR_SECTIONS.find((s) => s.kind === 'affinity')?.cpuModel ||
          'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz';
      if (!appCtx.state.isaByVm[vm.id]) {
        const initObj = {
          nested: true,
          legacyOs: false,
          migrationEnabled: false,
          migrationMode: 'MinimumFeatureSet',
          cpuBrand: ''
        };
        appCtx.state.isaByVm[vm.id] = {
          saved: { ...initObj },
          draft: { ...initObj }
        };
      }
      const store = appCtx.state.isaByVm[vm.id];
      const d = store.draft;
      const s = store.saved;
      const dirty =
        d.nested !== s.nested ||
        d.legacyOs !== s.legacyOs ||
        d.migrationEnabled !== s.migrationEnabled ||
        d.migrationMode !== s.migrationMode ||
        d.cpuBrand !== s.cpuBrand;
      const vmNotOff = !appCtx.isVmPoweredOff(vm);
      const isaSaving = Boolean(vm?.id && appCtx.state._isaSavingByVm?.[vm.id]);
      const disabled = vmNotOff || isaSaving;
      const isaProcStates = vm?.id ? appCtx.state.procStatesByVm?.[vm.id] : null;
      const isaHostArch = appCtx.resolveHostArchLower();
      const isArm64Host = isaHostArch.includes('arm');
      const isaVmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
      const evalIsaLocalLock = (fieldId, { minVmVersion = '', requiresX64 = false, isNested = false } = {}) => {
        const obs = appCtx.resolveObservationDisabled(isaProcStates, fieldId);
        if (obs) return { disabled: true, turnOffOnly: false, reason: obs.reason, tone: obs.tone };
        if (minVmVersion && isVmVersionBelow(vm, minVmVersion)) {
          return {
            disabled: true,
            turnOffOnly: false,
            reason: tf('需要虚拟机配置版本 {0} 或更高', minVmVersion),
            tone: 'hard'
          };
        }
        if (isNested && isArm64Host) {
          if (s.nested === true) {
            return {
              disabled: vmNotOff || isaSaving,
              turnOffOnly: true,
              reason: vmNotOff ? t('需要先关闭虚拟机') : t('ARM64 宿主机不支持嵌套虚拟化，仅允许关闭'),
              tone: vmNotOff ? 'action' : 'hard'
            };
          }
          return {
            disabled: true,
            turnOffOnly: false,
            reason: t('ARM64 宿主机不支持嵌套虚拟化'),
            tone: 'hard'
          };
        }
        if (requiresX64 && isArm64Host) {
          return {
            disabled: true,
            turnOffOnly: false,
            reason: t('当前宿主机架构不支持'),
            tone: 'hard'
          };
        }
        if (vmNotOff) {
          return { disabled: true, turnOffOnly: false, reason: t('需要先关闭虚拟机'), tone: 'action' };
        }
        if (isaSaving) {
          return { disabled: true, turnOffOnly: false, reason: '', tone: 'action' };
        }
        return { disabled: false, turnOffOnly: false, reason: '', tone: 'action' };
      };
      const evalIsaFieldLock = (fieldId, opts = {}) => {
        const cond = getVmFieldCondition(vm, isaVmDetail, `Processor.${fieldId}`, () => {
          const local = evalIsaLocalLock(fieldId, opts);
          return {
            canModify: !local.disabled,
            reason: local.reason,
            isHardUnsupported: local.tone === 'hard'
          };
        });
        if (cond.source === 'server') {
          const turnOffOnly = Boolean(opts?.isNested && isArm64Host && s.nested === true && cond.canModify);
          if (!cond.canModify) {
            return { disabled: true, turnOffOnly: false, reason: cond.reason, tone: cond.isHardUnsupported ? 'hard' : 'action' };
          }
          if (turnOffOnly) {
            return { disabled: isaSaving, turnOffOnly: true, reason: t('ARM64 宿主机不支持嵌套虚拟化，仅允许关闭'), tone: 'hard' };
          }
          return { disabled: isaSaving, turnOffOnly: false, reason: '', tone: 'action' };
        }
        return evalIsaLocalLock(fieldId, opts);
      };
      const nestedLock = evalIsaFieldLock('ExposeVirtualizationExtensions', { minVmVersion: '8.0', isNested: true });
      const legacyLock = evalIsaFieldLock('CompatibilityForOlderOperatingSystemsEnabled', { requiresX64: true });
      const migEnabledLock = evalIsaFieldLock('CompatibilityForMigrationEnabled', { requiresX64: true });
      const migModeLock = evalIsaFieldLock('CompatibilityForMigrationMode', { minVmVersion: '10.0', requiresX64: true });
      const migThreeLocked = migEnabledLock.disabled || migModeLock.disabled;
      const migThreeReason = migEnabledLock.disabled ? migEnabledLock.reason : migModeLock.reason;
      const migThreeTone = migEnabledLock.disabled ? migEnabledLock.tone : migModeLock.tone;
      const brandLock = evalIsaFieldLock('CpuBrandString', { minVmVersion: '10.0', requiresX64: true });
      const variant = appCtx.state.isaVariant || 'grid-2x2';
      const migDesign = appCtx.state.isaMigDesign || 'three-way';
      const migTerms = appCtx.state.isaMigTerms || 'friendly';
      const legacyTitle = t(appCtx.state.isaLegacyName || '老旧系统兼容');

      const termMap = {
        friendly: {
          cardTitle: t('跨机迁移兼容'),
          subCardTitle: t('迁移兼容范围'),
          minLabel: t('通用模式'),
          clusterLabel: t('集群模式'),
          offHint: t('完整性能'),
          minHint: t('兼容任意同厂主机'),
          clusterHint: t('兼容集群内节点')
        },
        scene: {
          cardTitle: t('跨机迁移兼容'),
          subCardTitle: t('可迁移目标范围'),
          minLabel: t('任意同厂主机'),
          clusterLabel: t('集群内节点'),
          offHint: t('仅限同款 CPU'),
          minHint: t('跨代同厂可迁移'),
          clusterHint: t('集群节点可迁移')
        },
        concise: {
          cardTitle: t('迁移兼容'),
          subCardTitle: t('兼容指令集'),
          minLabel: t('最小特征集'),
          clusterLabel: t('集群公共集'),
          offHint: t('宿主机全部指令'),
          minHint: t('固定最小特征集'),
          clusterHint: t('集群公共特征集')
        }
      };
      const migTerm = termMap[migTerms] || termMap.friendly;

      const nestedLabel = appCtx.renderSettingLabelHtml(
        t('嵌套虚拟化'),
        t('允许在这台虚拟机里面再运行虚拟机、容器或子系统'),
        nestedLock.reason,
        nestedLock.tone
      );
      const legacyLabel = appCtx.renderSettingLabelHtml(
        legacyTitle,
        t('屏蔽部分新款 CPU 指令，让 Windows 7 等老系统能正常安装启动（会少许降低性能）'),
        legacyLock.reason,
        legacyLock.tone
      );
      const migDescText = t('只在需把虚拟机热迁移到不同型号 CPU 的电脑时开启。\n通用模式：只保留基础指令。\n集群模式：保留集群节点共有的指令。');
      const migLabel = appCtx.renderSettingLabelHtml(
        migTerm.cardTitle,
        migDescText,
        migThreeReason,
        migThreeTone
      );
      const brandLabel = appCtx.renderSettingLabelHtml(
        t('自定义 CPU 名称'),
        t('修改虚拟机里显示出来的 CPU 名称，留空则显示宿主机真实型号'),
        brandLock.reason,
        brandLock.tone
      );

      const brandPlaceholder = '';
      const escTitle = (reason) => (reason ? `title="${appCtx.escapeHtmlText(reason)}"` : '');

      const renderThreeWayPillHtml = (inlineWidth = false) => `
        <div class="isa-pill-track cols-3" ${inlineWidth ? 'style="width:310px;flex-shrink:0;"' : ''}>
          <button type="button" class="isa-pill-btn ${!d.migrationEnabled ? 'active' : ''}" data-isa-three="off" ${migEnabledLock.disabled ? 'disabled aria-disabled="true"' : ''}>${t('关闭')}</button>
          <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'MinimumFeatureSet' ? 'active' : ''}" data-isa-three="MinimumFeatureSet" ${migThreeLocked ? 'disabled aria-disabled="true"' : ''}>${migTerm.minLabel}</button>
          <button type="button" class="isa-pill-btn ${d.migrationEnabled && d.migrationMode === 'CommonClusterFeatureSet' ? 'active' : ''}" data-isa-three="CommonClusterFeatureSet" ${migThreeLocked ? 'disabled aria-disabled="true"' : ''}>${migTerm.clusterLabel}</button>
        </div>
      `;

      const renderBoolPillHtml = (key, val, lockObj) => {
        const offDis = Boolean(lockObj?.disabled);
        const onDis = Boolean(lockObj?.disabled || (lockObj?.turnOffOnly && !val));
        return `
          <div class="isa-pill-track">
            <button type="button" class="isa-pill-btn ${!val ? 'active' : ''}" data-isa-bool-key="${key}" data-isa-bool-val="false" ${offDis ? 'disabled aria-disabled="true"' : ''}>${t('关闭')}</button>
            <button type="button" class="isa-pill-btn ${val ? 'active' : ''}" data-isa-bool-key="${key}" data-isa-bool-val="true" ${onDis ? 'disabled aria-disabled="true"' : ''}>${t('开启')}</button>
          </div>
        `;
      };

      const renderIsaSwitchHtml = (key, checked, lockObj) => {
        const swDis = Boolean(lockObj?.disabled || (lockObj?.turnOffOnly && !checked));
        return `<div class="winui-switch ${checked ? 'on' : ''}${swDis ? ' disabled is-locked' : ''}" data-bound-switch="true" data-isa-toggle="${key}"${swDis ? ' aria-disabled="true"' : ''}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>`;
      };

      let gridBodyHtml = '';
      if (variant === 'single-row-equal') {
        gridBodyHtml = `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-1row ${nestedLock.disabled ? 'is-disabled' : ''}" ${escTitle(nestedLock.reason)}>
              <div class="isa-card-row">
                ${nestedLabel}
                ${renderIsaSwitchHtml('nested', d.nested, nestedLock)}
              </div>
            </div>
            <div class="isa-card uniform-1row ${legacyLock.disabled ? 'is-disabled' : ''}" ${escTitle(legacyLock.reason)}>
              <div class="isa-card-row">
                ${legacyLabel}
                ${renderIsaSwitchHtml('legacyOs', d.legacyOs, legacyLock)}
              </div>
            </div>
            <div class="isa-card uniform-1row span-2 ${migThreeLocked ? 'is-disabled' : ''}" ${escTitle(migThreeReason)}>
              <div class="isa-card-row">
                ${migLabel}
                ${renderThreeWayPillHtml(true)}
              </div>
            </div>
            <div class="isa-card uniform-1row span-2 ${brandLock.disabled ? 'is-disabled' : ''}" ${escTitle(brandLock.reason)}>
              <div class="isa-card-row">
                ${brandLabel}
                <input type="text" class="winui-textbox" id="isaBrandInput" style="width:310px;height:32px;flex-shrink:0;" value="${appCtx.escapeHtmlText(d.cpuBrand)}" placeholder="${appCtx.escapeHtmlText(brandPlaceholder)}" ${brandLock.disabled ? 'disabled' : ''} />
              </div>
            </div>
          </div>
        `;
      } else if (variant === 'grid-switch-equal') {
        gridBodyHtml = `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-2row ${nestedLock.disabled ? 'is-disabled' : ''}" ${escTitle(nestedLock.reason)}>
              <div class="isa-card-row">
                ${nestedLabel}
              </div>
              <div class="isa-card-row" style="min-height:38px;">
                <span style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">${d.nested ? t('已开启') : t('已关闭')}</span>
                ${renderIsaSwitchHtml('nested', d.nested, nestedLock)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${legacyLock.disabled ? 'is-disabled' : ''}" ${escTitle(legacyLock.reason)}>
              <div class="isa-card-row">
                ${legacyLabel}
              </div>
              <div class="isa-card-row" style="min-height:38px;">
                <span style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">${d.legacyOs ? t('已开启') : t('已关闭')}</span>
                ${renderIsaSwitchHtml('legacyOs', d.legacyOs, legacyLock)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${migThreeLocked ? 'is-disabled' : ''}" ${escTitle(migThreeReason)}>
              <div class="isa-card-row">
                ${migLabel}
              </div>
              <div class="isa-sub-full">
                ${renderThreeWayPillHtml(false)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${brandLock.disabled ? 'is-disabled' : ''}" ${escTitle(brandLock.reason)}>
              <div class="isa-card-row">
                ${brandLabel}
              </div>
              <input type="text" class="winui-textbox" id="isaBrandInput" style="width:100%;height:32px;" value="${appCtx.escapeHtmlText(d.cpuBrand)}" placeholder="${appCtx.escapeHtmlText(brandPlaceholder)}" ${brandLock.disabled ? 'disabled' : ''} />
            </div>
          </div>
        `;
      } else {
        gridBodyHtml = `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-2row ${nestedLock.disabled ? 'is-disabled' : ''}" ${escTitle(nestedLock.reason)}>
              <div class="isa-card-row">
                ${nestedLabel}
              </div>
              <div class="isa-sub-full">
                ${renderBoolPillHtml('nested', d.nested, nestedLock)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${legacyLock.disabled ? 'is-disabled' : ''}" ${escTitle(legacyLock.reason)}>
              <div class="isa-card-row">
                ${legacyLabel}
              </div>
              <div class="isa-sub-full">
                ${renderBoolPillHtml('legacyOs', d.legacyOs, legacyLock)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${migThreeLocked ? 'is-disabled' : ''}" ${escTitle(migThreeReason)}>
              <div class="isa-card-row">
                ${migLabel}
              </div>
              <div class="isa-sub-full">
                ${renderThreeWayPillHtml(false)}
              </div>
            </div>
            <div class="isa-card uniform-2row ${brandLock.disabled ? 'is-disabled' : ''}" ${escTitle(brandLock.reason)}>
              <div class="isa-card-row">
                ${brandLabel}
              </div>
              <input type="text" class="winui-textbox" id="isaBrandInput" style="width:100%;height:32px;" value="${appCtx.escapeHtmlText(d.cpuBrand)}" placeholder="${appCtx.escapeHtmlText(brandPlaceholder)}" ${brandLock.disabled ? 'disabled' : ''} />
            </div>
          </div>
        `;
      }

      host.innerHTML = `
        <div class="proc-group-stack">
          ${gridBodyHtml}
        </div>
      `;
      appCtx.setPageTabsTrailingAction(
        `<button class="winui-btn" id="isaRevertBtn" ${dirty && !isaSaving ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="isaApplyBtn" ${dirty && !disabled ? '' : 'disabled'} type="button">${t('应用')}</button>`,
        null
      );

      const lockByKey = { nested: nestedLock, legacyOs: legacyLock, migrationEnabled: migEnabledLock };

      host.querySelectorAll('[data-isa-toggle]').forEach((sw) => {
        sw.addEventListener('click', () => {
          if (disabled || appCtx.isControlDisabled?.(sw)) return;
          const key = sw.getAttribute('data-isa-toggle');
          const lk = lockByKey[key];
          if (lk?.disabled) return;
          const nextVal = !d[key];
          if (lk?.turnOffOnly && nextVal) return;
          d[key] = nextVal;
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        });
      });

      host.querySelectorAll('[data-isa-bool-key]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (disabled || btn.disabled) return;
          const key = btn.getAttribute('data-isa-bool-key');
          const lk = lockByKey[key];
          if (lk?.disabled) return;
          const nextVal = btn.getAttribute('data-isa-bool-val') === 'true';
          if (lk?.turnOffOnly && nextVal) return;
          d[key] = nextVal;
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        });
      });

      host.querySelectorAll('[data-isa-three]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (disabled || btn.disabled) return;
          const val = btn.getAttribute('data-isa-three');
          if (val === 'off') {
            if (migEnabledLock.disabled) return;
            d.migrationEnabled = false;
          } else {
            if (migThreeLocked) return;
            d.migrationEnabled = true;
            d.migrationMode = val;
          }
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        });
      });

      host.querySelectorAll('[data-isa-mode]').forEach((btn) => {
        btn.addEventListener('click', () => {
          if (disabled || btn.disabled || migModeLock.disabled || !d.migrationEnabled) return;
          d.migrationMode = btn.getAttribute('data-isa-mode');
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        });
      });

      const brandInp = host.querySelector('#isaBrandInput');
      brandInp?.addEventListener('input', () => {
        d.cpuBrand = brandInp.value;
        const nextDirty =
          d.nested !== s.nested ||
          d.legacyOs !== s.legacyOs ||
          d.migrationEnabled !== s.migrationEnabled ||
          d.migrationMode !== s.migrationMode ||
          d.cpuBrand !== s.cpuBrand;
        const revBtn = document.getElementById('isaRevertBtn');
        const appBtn = document.getElementById('isaApplyBtn');
        if (revBtn) revBtn.disabled = !nextDirty;
        if (appBtn) appBtn.disabled = !nextDirty || disabled;
      });

      document.getElementById('isaRevertBtn')?.addEventListener('click', () => {
        store.draft = { ...store.saved };
        renderProcessorSection(host, sec);
        appCtx.bindSettingsHostControls(host);
      });

      document.getElementById('isaApplyBtn')?.addEventListener('click', () => {
        const changedProps = [];
        const vals = {};
        if (d.nested !== s.nested) {
          changedProps.push('ExposeVirtualizationExtensions');
          vals.ExposeVirtualizationExtensions = Boolean(d.nested);
        }
        if (d.legacyOs !== s.legacyOs) {
          changedProps.push('CompatibilityForOlderOperatingSystemsEnabled');
          vals.CompatibilityForOlderOperatingSystemsEnabled = Boolean(d.legacyOs);
        }
        if (d.migrationEnabled !== s.migrationEnabled) {
          changedProps.push('CompatibilityForMigrationEnabled');
          vals.CompatibilityForMigrationEnabled = Boolean(d.migrationEnabled);
        }
        if (d.migrationMode !== s.migrationMode) {
          changedProps.push('CompatibilityForMigrationMode');
          vals.CompatibilityForMigrationMode = d.migrationMode || 'MinimumFeatureSet';
        }
        if (d.cpuBrand !== s.cpuBrand) {
          changedProps.push('CpuBrandString');
          vals.CpuBrandString = d.cpuBrand || '';
        }
        if (appCtx.serverAdapter.isLive && vm && !vm._empty && changedProps.length > 0) {
          const targetVmId = vm.id;
          const savingMap = (appCtx.state._isaSavingByVm ||= {});
          if (savingMap[targetVmId]) return;
          savingMap[targetVmId] = true;
          const submittedDraft = { ...store.draft };
          const revBtn = document.getElementById('isaRevertBtn');
          const appBtn = document.getElementById('isaApplyBtn');
          if (revBtn) revBtn.disabled = true;
          if (appBtn) appBtn.disabled = true;
          const endWrite = appCtx.beginVmWrite?.(targetVmId);
          const isStillOnIsa = () =>
            appCtx.getVm()?.id === targetVmId &&
            appCtx.state.navTarget === 'vm' &&
            appCtx.state.activeTabKey === 'processor' &&
            PROCESSOR_SECTIONS[appCtx.state.processorSectionIdx] === sec;
          Promise.resolve()
            .then(() => appCtx.serverAdapter.saveProcessorSettings(targetVmId, vals, changedProps))
            .then(() => {
              const targetStore = appCtx.state.isaByVm?.[targetVmId] || store;
              targetStore.saved = { ...submittedDraft };
              targetStore.draft = { ...submittedDraft };
              appCtx.showNotice(t('已应用'));
            })
            .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存指令集配置失败') }))
            .finally(() => {
              delete savingMap[targetVmId];
              endWrite?.();
              if (isStillOnIsa()) {
                renderProcessorSection(host, sec);
                appCtx.bindSettingsHostControls(host);
              }
            });
          return;
        }
        store.saved = { ...store.draft };
        renderProcessorSection(host, sec);
        appCtx.bindSettingsHostControls(host);
        appCtx.showNotice(t('已应用'));
      });
      return;
    }

    // Section 5: 处理器拓扑 — 意图驱动拓扑划分交互 vs 原始 WMI 除数输入
    if (sec.titleEnShort === 'Topology') {
      sec.fields.forEach((f) => {
        if (f.savedValue === undefined) f.savedValue = f.value;
      });
      if (!appCtx.state.topologyUiMode) appCtx.state.topologyUiMode = 'intent';

      const topoVm = appCtx.getVm();
      const vcpu = Math.max(1, appCtx.getEffectiveVmCores(topoVm));

      // Pure Planner: Convert between High-level Intent & Low-level WMI fields
      const readIntentFromFields = () => {
        const smt = appCtx.getProcessorField('SmtMode')?.value || 'Inherit';
        const maxPerNuma = Math.max(1, parseInt(appCtx.getProcessorField('MaxProcessorsPerNumaNode')?.value || String(vcpu), 10) || vcpu);
        const maxNumaPerSocket = Math.max(1, parseInt(appCtx.getProcessorField('MaxNumaNodesPerSocket')?.value || '1', 10) || 1);
        const maxPerL3Raw = parseInt(appCtx.getProcessorField('MaxProcessorCountPerL3')?.value || '0', 10) || 0;
        const maxClusterRaw = parseInt(appCtx.getProcessorField('MaxClusterCountPerSocket')?.value || '0', 10) || 0;
        const l3Dist = appCtx.getProcessorField('L3DistributionPolicy')?.value || 'SmallToLarge';
        const l3Ways = parseInt(appCtx.getProcessorField('L3CacheWays')?.value || '0', 10) || 0;

        const numaCount = Math.max(1, Math.min(vcpu, Math.ceil(vcpu / maxPerNuma)));
        const socketCount = Math.max(1, Math.min(numaCount, Math.ceil(numaCount / maxNumaPerSocket)));
        const vpPerNode = Math.ceil(vcpu / numaCount);
        const l3PerNode = maxPerL3Raw > 0 ? Math.max(1, Math.ceil(vpPerNode / maxPerL3Raw)) : 0; // 0 = 自动

        return {
          smt,
          socketCount,
          numaCount,
          l3PerNode,
          clustersPerSocket: maxClusterRaw, // 0 = 自动, 1..8
          l3Dist,
          l3Ways,
          // Derived WMI values:
          wmiMaxPerNuma: maxPerNuma,
          wmiMaxNumaPerSocket: maxNumaPerSocket,
          wmiMaxPerL3: maxPerL3Raw,
          wmiMaxCluster: maxClusterRaw
        };
      };

      // Compute exact Hyper-V achievable discrete counts for NUMA & Sockets
      const getAchievableCounts = (total) => {
        const set = new Set();
        for (let k = 1; k <= total; k++) {
          set.add(Math.ceil(total / k));
        }
        return Array.from(set).sort((a, b) => a - b);
      };
      const validNumaSteps = getAchievableCounts(vcpu);
      const snapToSteps = (val, steps) =>
        steps.reduce((best, s) => (Math.abs(s - val) < Math.abs(best - val) ? s : best), steps[0]);

      const writeIntentToFields = (intent) => {
        const validNuma = snapToSteps(Math.max(1, Math.min(vcpu, intent.numaCount)), validNumaSteps);
        const validSocketSteps = getAchievableCounts(validNuma);
        const validSockets = snapToSteps(Math.max(1, Math.min(validNuma, intent.socketCount)), validSocketSteps);
        // Find exact MaxProcessorsPerNumaNode that yields validNuma (prefer largest/evenly balanced)
        let maxPerNuma = Math.ceil(vcpu / validNuma);
        while (maxPerNuma > 1 && Math.ceil(vcpu / maxPerNuma) !== validNuma) maxPerNuma--;
        let maxNumaPerSocket = Math.ceil(validNuma / validSockets);
        while (maxNumaPerSocket > 1 && Math.ceil(validNuma / maxNumaPerSocket) !== validSockets) maxNumaPerSocket--;
        const vpPerNode = maxPerNuma;
        const maxPerL3 = intent.l3PerNode > 0 ? Math.max(1, Math.ceil(vpPerNode / intent.l3PerNode)) : '';
        const maxCluster = intent.clustersPerSocket > 0 ? String(Math.min(8, Math.max(1, intent.clustersPerSocket))) : '';

        const setF = (id, val) => {
          const f = appCtx.getProcessorField(id);
          if (f) f.value = String(val);
        };
        setF('SmtMode', intent.smt);
        setF('MaxProcessorsPerNumaNode', maxPerNuma);
        setF('MaxNumaNodesPerSocket', maxNumaPerSocket);
        setF('MaxProcessorCountPerL3', maxPerL3);
        setF('MaxClusterCountPerSocket', maxCluster);
        setF('L3DistributionPolicy', intent.l3Dist);
        setF('L3CacheWays', intent.l3Ways);
      };

      const computeL3BucketsPreview = (vpInNode, maxPerL3, policy) => {
        if (!maxPerL3 || maxPerL3 <= 0) return [`${vpInNode}`];
        const count = Math.ceil(vpInNode / maxPerL3);
        if (count <= 1) return [`${vpInNode}`];
        if (policy === 'EvenSmallToLarge' || policy === 'EvenLargeToSmall') {
          const base = Math.floor(vpInNode / count);
          const rem = vpInNode % count;
          const arr = Array.from({ length: count }, (_, i) => (i < rem ? base + 1 : base));
          return policy === 'EvenSmallToLarge' ? arr.reverse() : arr;
        }
        const full = count - 1;
        const rem = vpInNode - full * maxPerL3;
        const arr = [...Array(full).fill(maxPerL3), rem];
        return policy === 'SmallToLarge' ? arr.slice().reverse() : arr;
      };

      const cur = readIntentFromFields();
      const dynamicMemOn = Boolean(appCtx.getMemoryField('DynamicMemoryEnabled')?.value);
      const maxTopoSockets = dynamicMemOn ? 1 : (cur.smt === 'MultiThread' ? Math.max(1, Math.ceil(vcpu / 2)) : vcpu);
      const maxTopoNuma = dynamicMemOn ? 1 : vcpu;
      const isSingleVcpu = vcpu <= 1;
      const topoSocketSteps = validNumaSteps.filter((n) => n <= maxTopoSockets);
      if (!topoSocketSteps.length) topoSocketSteps.push(1);
      const topoNumaSteps = validNumaSteps.filter((n) => n <= maxTopoNuma);
      if (!topoNumaSteps.length) topoNumaSteps.push(1);
      const dynMemReason = t('开启动态内存时，虚拟 NUMA 与插槽拓扑会被 Hyper-V 自动折叠为单路单节点');
      const singleVcpuReason = t('当前仅 1 个 vCPU，无需拆分');
      const curVmForTopo = appCtx.getVm();
      const topoRuntimeLocked = !appCtx.isVmPoweredOff(curVmForTopo);
      const topoRunReason = topoRuntimeLocked ? t('需要先关闭虚拟机') : '';
      const topoVmDetail = curVmForTopo?.id ? (appCtx.getVmDetail?.(curVmForTopo.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[curVmForTopo.id] ?? null) : null;
      const evalTopoCond = (propId) => getVmFieldCondition(curVmForTopo, topoVmDetail, `Processor.${propId}`, () => ({
        canModify: !topoRuntimeLocked,
        reason: topoRunReason
      }));
      const smtCond = evalTopoCond('SmtMode');
      const socketCond = evalTopoCond('MaxNumaNodesPerSocket');
      const numaCond = evalTopoCond('MaxProcessorsPerNumaNode');
      const l3Cond = evalTopoCond('MaxProcessorCountPerL3');
      const clusterCond = evalTopoCond('MaxClusterCountPerSocket');
      const l3DistCond = evalTopoCond('L3DistributionPolicy');
      const l3WaysCond = evalTopoCond('L3CacheWays');
      const smtLocked = !smtCond.canModify;
      const smtLockReason = !smtCond.canModify ? (smtCond.reason || topoRunReason) : '';
      const smtLockTone = smtCond.isHardUnsupported ? 'hard' : 'action';
      const socketCondLocked = !socketCond.canModify;
      const socketCondReason = socketCondLocked ? (socketCond.reason || topoRunReason) : '';
      const numaCondLocked = !numaCond.canModify;
      const numaCondReason = numaCondLocked ? (numaCond.reason || topoRunReason) : '';
      const l3CondLocked = !l3Cond.canModify;
      const l3CondReason = l3CondLocked ? (l3Cond.reason || topoRunReason) : '';
      const clusterLocked = !clusterCond.canModify;
      const clusterLockReason = clusterLocked ? (clusterCond.reason || topoRunReason) : '';
      const clusterLockTone = clusterCond.isHardUnsupported ? 'hard' : 'action';
      const l3DistCondLocked = !l3DistCond.canModify;
      const l3DistCondReason = l3DistCondLocked ? (l3DistCond.reason || topoRunReason) : '';
      const waysLocked = !l3WaysCond.canModify;
      const waysLockReason = waysLocked ? (l3WaysCond.reason || topoRunReason) : '';
      const waysLockTone = l3WaysCond.isHardUnsupported ? 'hard' : 'action';
      if (dynamicMemOn) {
        cur.numaCount = 1;
        cur.socketCount = 1;
      } else if (cur.socketCount > maxTopoSockets) {
        cur.socketCount = maxTopoSockets;
      }
      const vpPerNode = Math.ceil(vcpu / cur.numaCount);
      const totalL3 = cur.l3PerNode > 0 ? cur.numaCount * cur.l3PerNode : cur.numaCount;
      const hasUnevenL3 = cur.wmiMaxPerL3 > 0 && vpPerNode % cur.wmiMaxPerL3 !== 0 && Math.ceil(vpPerNode / cur.wmiMaxPerL3) > 1;
      const bucketArr = computeL3BucketsPreview(vpPerNode, cur.wmiMaxPerL3, cur.l3Dist);
      const coreDesc =
        cur.smt === 'SingleThread'
          ? tf('{0} 核 {1} 线程', vcpu, vcpu)
          : cur.smt === 'MultiThread'
          ? tf('{0} 核 {1} 线程', Math.max(1, Math.ceil(vcpu / 2)), vcpu)
          : tf('{0} vCPU（自动超线程）', vcpu);

      const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);

      if (appCtx.state.topologyUiMode === 'intent') {
        const smtLabel = appCtx.renderSettingLabelHtml(t('超线程'), t('自动：跟随宿主机每核心线程数。\n关闭：每个虚拟核心 1 个线程。\n开启：每 2 个逻辑 CPU 组成 1 个双线程物理核心。'), smtLockReason, smtLockTone);
        const socketDisabled = socketCondLocked || dynamicMemOn || isSingleVcpu || topoSocketSteps.length <= 1;
        const numaDisabled = numaCondLocked || dynamicMemOn || isSingleVcpu || topoNumaSteps.length <= 1;
        const l3Disabled = l3CondLocked || isSingleVcpu || vpPerNode <= 1;
        const l3DistReason = l3DistCondLocked
          ? l3DistCondReason
          : cur.l3PerNode === 0
            ? t('每节点 L3 域为自动，无需配置')
            : cur.l3PerNode === 1
              ? t('每节点 L3 域仅为 1 组，无需配置')
              : '';
        const socketLabel = appCtx.renderSettingLabelHtml(t('插槽'), t('设置虚拟机呈现给操作系统的虚拟 CPU 插槽数量，每个插槽可包含一个或多个 NUMA 节点。'), socketCondReason || (dynamicMemOn ? dynMemReason : isSingleVcpu ? singleVcpuReason : ''), socketCondLocked && socketCond.isHardUnsupported ? 'hard' : 'action');
        const numaLabel = appCtx.renderSettingLabelHtml(t('NUMA 节点'), t('设置虚拟 NUMA 节点数量，合理匹配宿主机节点可降低跨节点内存访问延迟。'), numaCondReason || (dynamicMemOn ? dynMemReason : isSingleVcpu ? singleVcpuReason : ''), numaCondLocked && numaCond.isHardUnsupported ? 'hard' : 'action');
        const l3CountLabel = appCtx.renderSettingLabelHtml(t('每节点 L3 域'), t('设置每个 NUMA 节点内拆分的虚拟 L3 缓存域数量（自动表示整节点共享 1 块 L3）。'), l3CondReason || (isSingleVcpu ? singleVcpuReason : vpPerNode <= 1 ? t('每个 NUMA 节点仅 1 个 vCPU，无需拆分') : ''), l3CondLocked && l3Cond.isHardUnsupported ? 'hard' : 'action');
        const clusterLabel = appCtx.renderSettingLabelHtml(t('每插槽簇数'), t('设置每个虚拟 CPU 插槽内划分的处理器簇数量（1～8，自动由 Hyper-V 默认处理）。'), clusterLockReason, clusterLockTone);
        const l3DistLabel = appCtx.renderSettingLabelHtml(
          t('L3 余数分配'),
          tf('当节点内 {0} 个核心无法被 {1} 组 L3 整除时，决定各缓存域的核心排布（当前：{2}）。', vpPerNode, cur.l3PerNode || 1, bucketArr.join(' + ')),
          l3DistReason
        );
        const l3WaysLabel = appCtx.renderSettingLabelHtml(t('L3 缓存路数'), t('设置传入虚拟化引擎的 L3 缓存相联路数参数（0 为默认）。'), waysLockReason, waysLockTone);

        const smtPills = [
          ['Inherit', t('自动')],
          ['SingleThread', t('关闭')],
          ['MultiThread', t('开启')]
        ]
          .map(
            ([val, text]) =>
              `<button type="button" class="isa-pill-btn ${cur.smt === val ? 'active' : ''}${smtLocked ? ' is-disabled' : ''}" data-topo-smt="${val}" ${smtLocked ? `disabled aria-disabled="true" title="${appCtx.escapeHtmlText(smtLockReason)}"` : ''}>${text}</button>`
          )
          .join('');

        const distLocked = l3DistCondLocked || cur.l3PerNode <= 1;
        const distPills = [
          ['SmallToLarge', t('由小到大')],
          ['LargeToSmall', t('由大到小')],
          ['EvenSmallToLarge', t('均匀小到大')],
          ['EvenLargeToSmall', t('均匀大到小')]
        ]
          .map(
            ([val, text]) =>
              `<button type="button" class="isa-pill-btn ${cur.l3Dist === val ? 'active' : ''}${distLocked ? ' is-disabled' : ''}" data-topo-dist="${val}" ${distLocked ? `disabled aria-disabled="true" title="${appCtx.escapeHtmlText(l3DistReason)}"` : ''}>${text}</button>`
          )
          .join('');

        const renderCoreTilesHtml = (startCpu, count) => {
          if (count > 24) {
            return `<span class="topo-core-chip">${tf('{0} 个逻辑 CPU（CPU {1}–{2}）', count, startCpu, startCpu + count - 1)}</span>`;
          }
          if (cur.smt === 'MultiThread') {
            const chips = [];
            for (let i = 0; i < count; i += 2) {
              const t0 = startCpu + i;
              const t1 = i + 1 < count ? startCpu + i + 1 : null;
              if (t1 === null) {
                chips.push(`<span class="topo-core-chip">${tf('核心 {0}', Math.floor(t0 / 2))}</span>`);
              } else {
                chips.push(
                  `<span class="topo-core-chip is-smt">${tf('核心 {0}', Math.floor(t0 / 2))}<span class="topo-thread-tag">${t0}</span><span class="topo-thread-tag">${t1}</span></span>`
                );
              }
            }
            return chips.join('');
          }
          if (cur.smt === 'SingleThread') {
            return Array.from({ length: count }, (_, i) => `<span class="topo-core-chip">${tf('核心 {0}', startCpu + i)}</span>`).join('');
          }
          return Array.from({ length: count }, (_, i) => `<span class="topo-core-chip">CPU ${startCpu + i}</span>`).join('');
        };

        const renderSocketsDiagramHtml = () => {
          const numaSizes = [];
          let remVcpu = vcpu;
          for (let n = 0; n < cur.numaCount; n++) {
            const remNuma = cur.numaCount - n;
            const take = Math.ceil(remVcpu / remNuma);
            if (take > 0) {
              numaSizes.push(take);
              remVcpu -= take;
            }
          }
          const actualNumaCount = numaSizes.length;
          let nextCpuId = 0;
          let numaOffset = 0;
          return Array.from({ length: cur.socketCount }, (_, sIdx) => {
            const remainingSockets = cur.socketCount - sIdx;
            const remainingNumas = actualNumaCount - numaOffset;
            if (remainingNumas <= 0) return '';
            const takeNumas = Math.min(cur.wmiMaxNumaPerSocket, Math.max(1, remainingNumas - (remainingSockets - 1)));
            const renderNodeContent = (nVcpus) => {
              const l3Buckets = cur.l3PerNode > 1 ? computeL3BucketsPreview(nVcpus, cur.wmiMaxPerL3, cur.l3Dist) : null;
              if (!l3Buckets) {
                const startId = nextCpuId;
                nextCpuId += nVcpus;
                return `<div class="topo-cores-wrap">${renderCoreTilesHtml(startId, nVcpus)}</div>`;
              }
              return `<div class="topo-l3-grid">${l3Buckets
                .map((bSize, lIdx) => {
                  const startId = nextCpuId;
                  nextCpuId += bSize;
                  return `
                    <div class="topo-l3-box">
                      <div class="topo-box-hdr">
                        <span>L3 ${lIdx}</span>
                        <span class="topo-box-sub">${tf('{0} 核', bSize)}</span>
                      </div>
                      <div class="topo-cores-wrap">${renderCoreTilesHtml(startId, bSize)}</div>
                    </div>
                  `;
                })
                .join('')}</div>`;
            };

            // Flatten: if this socket has only 1 NUMA, don't wrap in an extra NUMA box
            if (takeNumas === 1) {
              const nIdx = numaOffset++;
              const nVcpus = numaSizes[nIdx] || 1;
              const clusterBadge = cur.clustersPerSocket > 0 ? tf('，{0} 簇', cur.clustersPerSocket) : '';
              return `
                <div class="topo-socket-box">
                  <div class="topo-box-hdr">
                    <span>${tf('插槽 {0}', sIdx)}</span>
                    <span class="topo-box-sub" style="color:var(--VmHeaderCheckedBrush);">NUMA ${nIdx}${clusterBadge}</span>
                  </div>
                  ${renderNodeContent(nVcpus)}
                </div>
              `;
            }

            const socketNumasHtml = Array.from({ length: takeNumas }, () => {
              const nIdx = numaOffset++;
              const nVcpus = numaSizes[nIdx] || 1;
              return `
                <div class="topo-numa-box">
                  <div class="topo-box-hdr">
                    <span style="color:var(--VmHeaderCheckedBrush);">NUMA ${nIdx}</span>
                    <span class="topo-box-sub">${tf('{0} 核', nVcpus)}</span>
                  </div>
                  ${renderNodeContent(nVcpus)}
                </div>
              `;
            }).join('');

            const clusterBadge = cur.clustersPerSocket > 0 ? tf('，{0} 簇', cur.clustersPerSocket) : '';
            return `
              <div class="topo-socket-box">
                <div class="topo-box-hdr">
                  <span>${tf('插槽 {0}', sIdx)}</span>
                  <span class="topo-box-sub">${takeNumas} NUMA${clusterBadge}</span>
                </div>
                <div class="topo-numa-grid">${socketNumasHtml}</div>
              </div>
            `;
          }).join('');
        };

        const getStageClass = () =>
          `topo-diagram-stage ${cur.socketCount <= 1 ? 'is-single' : 'is-two'}`;

        const formatTopoHint = (kind, val) => {
          if (kind === 'socket') return isEnglish() ? `${val} socket(s)` : `${val} 路`;
          if (kind === 'numa') return tf('{0} 个', val);
          if (kind === 'l3') return val > 1 ? tf('{0} 组', val) : t('自动');
          if (kind === 'cluster') return val > 0 ? tf('{0} 簇', val) : t('自动');
          if (kind === 'ways') return val > 0 ? tf('{0} 路', val) : t('默认');
          return String(val);
        };

        const renderTopoSliderHtml = (kind, val, minVal, maxVal, hintText = '', forceDisabled = false) => {
          const span = Math.max(1, maxVal - minVal);
          const isDis = forceDisabled || maxVal <= minVal;
          const ratio = maxVal <= minVal ? 0 : Math.max(0, Math.min(1, (val - minVal) / span));
          return `
            <div
              class="winui-energy-slider mode-grip thumb-slim-bar ${isDis ? 'is-disabled' : ''}"
              data-topo-slider="${kind}"
              style="--energy-ratio:${ratio.toFixed(4)};"
              role="slider"
              aria-valuemin="${minVal}"
              aria-valuemax="${maxVal}"
              aria-valuenow="${val}"
              tabindex="${isDis ? '-1' : '0'}"
            >
              <div class="winui-energy-tooltip" data-topo-tooltip="${kind}">${appCtx.escapeHtmlText(hintText || formatTopoHint(kind, val))}</div>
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
        };

        const advParts = [];
        if (cur.l3PerNode > 1) advParts.push(tf('{0} 组 L3', cur.l3PerNode));
        if (cur.clustersPerSocket > 0) advParts.push(tf('{0} 簇', cur.clustersPerSocket));
        if (cur.l3Ways > 0) advParts.push(tf('{0} 路缓存', cur.l3Ways));
        const advSummary = advParts.length > 0 ? advParts.join(t('，')) : t('默认（无需调整）');

        host.innerHTML = `
          <div class="proc-group-stack" style="gap:8px;">
            <div class="isa-grid-2x2" style="gap:8px;">
              <div class="isa-card uniform-1row span-2 ${smtLocked ? 'is-disabled' : ''}">
                <div class="isa-card-row">
                  ${smtLabel}
                  <div class="isa-pill-track cols-3" style="width:310px;flex-shrink:0;">
                    ${smtPills}
                  </div>
                </div>
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card ${socketDisabled ? 'is-disabled' : ''}">
                <div class="energy-card-head">
                  ${socketLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoSocketValText" style="border:none;background:transparent;padding:0;">${cur.socketCount}</span>
                    <span class="energy-num-unit">${t('路')}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('socket', Math.max(0, topoSocketSteps.indexOf(snapToSteps(cur.socketCount, topoSocketSteps))), 0, Math.max(0, topoSocketSteps.length - 1), formatTopoHint('socket', cur.socketCount), socketDisabled)}
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card ${numaDisabled ? 'is-disabled' : ''}">
                <div class="energy-card-head">
                  ${numaLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoNumaValText" style="border:none;background:transparent;padding:0;">${cur.numaCount}</span>
                    <span class="energy-num-unit">${t('个')}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('numa', Math.max(0, topoNumaSteps.indexOf(snapToSteps(cur.numaCount, topoNumaSteps))), 0, Math.max(0, topoNumaSteps.length - 1), formatTopoHint('numa', cur.numaCount), numaDisabled)}
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card ${l3Disabled ? 'is-disabled' : ''}" id="topoL3Card">
                <div class="energy-card-head">
                  ${l3CountLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoL3ValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.l3PerNode > 1 ? cur.l3PerNode : t('自动')}</span>
                    <span class="energy-num-unit" id="topoL3UnitText">${cur.l3PerNode > 1 ? t('组') : ''}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1, 1, Math.max(1, vpPerNode), formatTopoHint('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1), l3Disabled)}
              </div>

              <div class="compute-energy-card is-top-right topo-slider-card ${clusterLocked ? 'is-disabled' : ''}">
                <div class="energy-card-head">
                  ${clusterLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoClusterValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.clustersPerSocket > 0 ? cur.clustersPerSocket : t('自动')}</span>
                    <span class="energy-num-unit" id="topoClusterUnitText">${cur.clustersPerSocket > 0 ? t('簇') : ''}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('cluster', cur.clustersPerSocket, 0, 8, formatTopoHint('cluster', cur.clustersPerSocket), clusterLocked)}
              </div>

              <div class="isa-card uniform-1row span-2 ${cur.l3PerNode <= 1 || l3DistCondLocked ? 'is-disabled' : ''}" id="topoL3DistCard">
                <div class="isa-card-row">
                  ${l3DistLabel}
                  <div class="isa-pill-track cols-4" style="width:388px;flex-shrink:0;">
                    ${distPills}
                  </div>
                </div>
              </div>

              <div class="compute-energy-card is-top-right span-2 topo-slider-card ${waysLocked ? 'is-disabled' : ''}">
                <div class="energy-card-head">
                  ${l3WaysLabel}
                  <div class="energy-val-inline">
                    <span class="energy-num-input compact-num" id="topoWaysValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.l3Ways > 0 ? cur.l3Ways : t('默认')}</span>
                    <span class="energy-num-unit" id="topoWaysUnitText">${cur.l3Ways > 0 ? t('路') : ''}</span>
                  </div>
                </div>
                ${renderTopoSliderHtml('ways', Math.min(64, cur.l3Ways), 0, 64, formatTopoHint('ways', cur.l3Ways), waysLocked)}
              </div>
            </div>

            <div class="topo-canvas-card" style="gap:8px;padding:10px 12px;">
              <div class="topo-box-hdr">
                <span>${t('预览')}</span>
                <span class="topo-box-sub">${tf('共 {0} 逻辑 CPU', vcpu)}</span>
              </div>
              <div class="${getStageClass()}" id="topoDiagramStage">
                ${renderSocketsDiagramHtml()}
              </div>
            </div>
          </div>
        `;
        appCtx.setPageTabsTrailingAction(
          `<button class="winui-btn" id="procGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="procGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('应用')}</button>`,
          null
        );

        host.querySelector('#topoAdvToggleBtn')?.addEventListener('click', () => {
          appCtx.state.topoAdvancedOpen = !appCtx.state.topoAdvancedOpen;
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        });

        host.querySelectorAll('[data-topo-slider]').forEach((sliderEl) => {
          const kind = sliderEl.getAttribute('data-topo-slider');
          const minVal = Number(sliderEl.getAttribute('aria-valuemin') || '0');
          const maxVal = Number(sliderEl.getAttribute('aria-valuemax') || '1');
          if (maxVal <= minVal) return;

          const applyTopoVal = (nextVal) => {
            if (sliderEl.classList.contains('is-disabled')) return;
            const curVpPerNode = Math.ceil(vcpu / cur.numaCount);
            if (kind === 'socket') {
              const stepIdx = Math.max(0, Math.min(topoSocketSteps.length - 1, Math.round(nextVal)));
              cur.socketCount = topoSocketSteps[stepIdx] ?? 1;
              if (cur.numaCount < cur.socketCount) cur.numaCount = cur.socketCount;
              const validForSock = getAchievableCounts(cur.numaCount);
              if (!validForSock.includes(cur.socketCount)) {
                cur.numaCount = snapToSteps(cur.numaCount, topoNumaSteps.filter((n) => getAchievableCounts(n).includes(cur.socketCount)));
              }
            } else if (kind === 'numa') {
              const stepIdx = Math.max(0, Math.min(topoNumaSteps.length - 1, Math.round(nextVal)));
              cur.numaCount = topoNumaSteps[stepIdx] ?? 1;
              if (cur.socketCount > cur.numaCount) cur.socketCount = cur.numaCount;
            } else if (kind === 'l3') {
              const l3Steps = getAchievableCounts(curVpPerNode);
              const snappedL3 = snapToSteps(Math.max(1, Math.min(curVpPerNode, nextVal)), l3Steps);
              cur.l3PerNode = snappedL3 <= 1 ? 0 : snappedL3;
            } else if (kind === 'cluster') {
              cur.clustersPerSocket = Math.max(0, Math.min(8, nextVal));
            } else if (kind === 'ways') {
              cur.l3Ways = Math.max(0, Math.min(64, nextVal));
            }

            writeIntentToFields(cur);
            const updated = readIntentFromFields();
            cur.socketCount = Math.min(maxTopoSockets, updated.socketCount);
            cur.numaCount = Math.min(maxTopoNuma, updated.numaCount);
            cur.l3PerNode = updated.l3PerNode;
            cur.clustersPerSocket = updated.clustersPerSocket;
            cur.l3Ways = updated.l3Ways;
            cur.wmiMaxPerNuma = updated.wmiMaxPerNuma;
            cur.wmiMaxNumaPerSocket = updated.wmiMaxNumaPerSocket;
            cur.wmiMaxPerL3 = updated.wmiMaxPerL3;
            cur.wmiMaxCluster = updated.wmiMaxCluster;

            const updateSliderUi = (k, val, lo, hi, hintText) => {
              const el = host.querySelector(`[data-topo-slider="${k}"]`);
              if (!el) return;
              const span = Math.max(1, hi - lo);
              el.style.setProperty('--energy-ratio', hi <= lo ? '0.0000' : Math.max(0, Math.min(1, (val - lo) / span)).toFixed(4));
              el.setAttribute('aria-valuenow', String(val));
              el.setAttribute('aria-valuemax', String(hi));
              const tip = host.querySelector(`[data-topo-tooltip="${k}"]`);
              if (tip && hintText !== undefined) tip.textContent = hintText;
            };

            const nextVpPerNode = Math.ceil(vcpu / cur.numaCount);
            const sockIdx = Math.max(0, topoSocketSteps.indexOf(snapToSteps(cur.socketCount, topoSocketSteps)));
            const numaIdx = Math.max(0, topoNumaSteps.indexOf(snapToSteps(cur.numaCount, topoNumaSteps)));
            updateSliderUi('socket', sockIdx, 0, Math.max(0, topoSocketSteps.length - 1), formatTopoHint('socket', cur.socketCount));
            updateSliderUi('numa', numaIdx, 0, Math.max(0, topoNumaSteps.length - 1), formatTopoHint('numa', cur.numaCount));
            updateSliderUi('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1, 1, Math.max(1, nextVpPerNode), formatTopoHint('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1));
            updateSliderUi('cluster', cur.clustersPerSocket, 0, 8, formatTopoHint('cluster', cur.clustersPerSocket));
            updateSliderUi('ways', Math.min(64, cur.l3Ways), 0, 64, formatTopoHint('ways', cur.l3Ways));
            const l3Card = host.querySelector('#topoL3Card');
            if (l3Card) l3Card.classList.toggle('is-disabled', l3CondLocked || isSingleVcpu || nextVpPerNode <= 1);

            const setT = (id, val) => {
              const el = host.querySelector(`#${id}`);
              if (el) el.textContent = val;
            };
            setT('topoSocketValText', String(cur.socketCount));
            setT('topoNumaValText', String(cur.numaCount));
            setT('topoL3ValText', cur.l3PerNode > 1 ? String(cur.l3PerNode) : t('自动'));
            setT('topoL3UnitText', cur.l3PerNode > 1 ? t('组') : '');
            setT('topoClusterValText', cur.clustersPerSocket > 0 ? String(cur.clustersPerSocket) : t('自动'));
            setT('topoClusterUnitText', cur.clustersPerSocket > 0 ? t('簇') : '');
            setT('topoWaysValText', cur.l3Ways > 0 ? String(cur.l3Ways) : t('默认'));
            setT('topoWaysUnitText', cur.l3Ways > 0 ? t('路') : '');

            const distCard = host.querySelector('#topoL3DistCard');
            if (distCard) {
              const nextDistLocked = l3DistCondLocked || cur.l3PerNode <= 1;
              distCard.classList.toggle('is-disabled', nextDistLocked);
              distCard.querySelectorAll('[data-topo-dist]').forEach((b) => {
                b.disabled = nextDistLocked;
                b.classList.toggle('is-disabled', nextDistLocked);
                if (nextDistLocked) b.setAttribute('aria-disabled', 'true');
                else b.removeAttribute('aria-disabled');
              });
            }

            const parts = [];
            if (cur.l3PerNode > 1) parts.push(tf('{0} 组 L3', cur.l3PerNode));
            if (cur.clustersPerSocket > 0) parts.push(tf('{0} 簇', cur.clustersPerSocket));
            if (cur.l3Ways > 0) parts.push(tf('{0} 路缓存', cur.l3Ways));
            setT('topoAdvSummaryText', parts.length > 0 ? parts.join(t('，')) : t('默认（无需调整）'));

            const stage = host.querySelector('#topoDiagramStage');
            if (stage) {
              stage.className = getStageClass();
              stage.innerHTML = renderSocketsDiagramHtml();
            }
            const dirty = isSecDirty();
            const rev = document.getElementById('procGroupRevertBtn');
            const app = document.getElementById('procGroupApplyBtn');
            if (rev) rev.disabled = !dirty;
            if (app) app.disabled = !dirty;
          };

          const updateFromClientX = (clientX) => {
            const rect = sliderEl.getBoundingClientRect();
            const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
            const liveMax = Number(sliderEl.getAttribute('aria-valuemax') || maxVal);
            applyTopoVal(Math.round(minVal + ratio * (liveMax - minVal)));
          };

          sliderEl.addEventListener('pointerdown', (e) => {
            if (e.button !== 0 || sliderEl.classList.contains('is-disabled')) return;
            e.preventDefault();
            sliderEl.classList.add('is-dragging');
            sliderEl.setPointerCapture(e.pointerId);
            updateFromClientX(e.clientX);
          });
          sliderEl.addEventListener('pointermove', (e) => {
            if (!sliderEl.classList.contains('is-dragging')) return;
            updateFromClientX(e.clientX);
          });
          const endDrag = (e) => {
            if (!sliderEl.classList.contains('is-dragging')) return;
            sliderEl.classList.remove('is-dragging');
            if (sliderEl.hasPointerCapture?.(e.pointerId)) {
              sliderEl.releasePointerCapture(e.pointerId);
            }
          };
          sliderEl.addEventListener('pointerup', endDrag);
          sliderEl.addEventListener('pointercancel', endDrag);
        });

        host.querySelectorAll('[data-topo-smt]').forEach((btn) => {
          btn.addEventListener('keydown', (e) => {
            if (smtLocked && (e.key === 'Enter' || e.key === ' ')) {
              e.preventDefault();
            }
          });
          btn.addEventListener('click', () => {
            if (smtLocked || btn.disabled || btn.getAttribute('aria-disabled') === 'true' || btn.classList.contains('is-disabled')) return;
            cur.smt = btn.getAttribute('data-topo-smt');
            writeIntentToFields(cur);
            renderProcessorSection(host, sec);
            appCtx.bindSettingsHostControls(host);
          });
        });

        host.querySelectorAll('[data-topo-dist]').forEach((btn) => {
          btn.addEventListener('keydown', (e) => {
            if ((l3DistCondLocked || cur.l3PerNode <= 1) && (e.key === 'Enter' || e.key === ' ')) {
              e.preventDefault();
            }
          });
          btn.addEventListener('click', () => {
            if (l3DistCondLocked || cur.l3PerNode <= 1 || btn.disabled || btn.getAttribute('aria-disabled') === 'true' || btn.classList.contains('is-disabled')) return;
            cur.l3Dist = btn.getAttribute('data-topo-dist');
            writeIntentToFields(cur);
            renderProcessorSection(host, sec);
            appCtx.bindSettingsHostControls(host);
          });
        });

        host.querySelectorAll('[data-topo-step]').forEach((btn) => {
          btn.addEventListener('click', () => {
            if (topoRuntimeLocked || btn.disabled) return;
            const kind = btn.getAttribute('data-topo-step');
            const dir = Number(btn.getAttribute('data-dir'));
            if (kind === 'socket') {
              cur.socketCount = Math.max(1, Math.min(vcpu, cur.socketCount + dir));
              if (cur.numaCount < cur.socketCount) cur.numaCount = cur.socketCount;
            } else if (kind === 'numa') {
              cur.numaCount = Math.max(1, Math.min(vcpu, cur.numaCount + dir));
              if (cur.socketCount > cur.numaCount) cur.socketCount = cur.numaCount;
            } else if (kind === 'l3') {
              const nextL3 = cur.l3PerNode === 0 && dir > 0 ? 2 : cur.l3PerNode === 2 && dir < 0 ? 0 : cur.l3PerNode + dir;
              cur.l3PerNode = Math.max(0, Math.min(vpPerNode, nextL3));
            } else if (kind === 'cluster') {
              cur.clustersPerSocket = Math.max(0, Math.min(8, cur.clustersPerSocket + dir));
            } else if (kind === 'ways') {
              cur.l3Ways = Math.max(0, Math.min(1024, cur.l3Ways + dir));
            }
            writeIntentToFields(cur);
            renderProcessorSection(host, sec);
            appCtx.bindSettingsHostControls(host);
          });
        });

        host.querySelector('#topoWaysInput')?.addEventListener('change', (e) => {
          if (topoRuntimeLocked) return;
          cur.l3Ways = Math.max(0, Math.min(1024, parseInt(e.target.value || '0', 10) || 0));
          writeIntentToFields(cur);
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        });

        document.getElementById('procGroupRevertBtn')?.addEventListener('click', () => {
          sec.fields.forEach((f) => {
            f.value = f.savedValue;
          });
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        });

        document.getElementById('procGroupApplyBtn')?.addEventListener('click', () => {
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
            const revBtn = document.getElementById('procGroupRevertBtn');
            const appBtn = document.getElementById('procGroupApplyBtn');
            if (revBtn) revBtn.disabled = true;
            if (appBtn) appBtn.disabled = true;
            const submitted = Object.fromEntries(sec.fields.map((f) => [f.id, f.value]));
            const endWrite = appCtx.beginVmWrite?.(targetVmId);
            const isStillOnTopo = () =>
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
              .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存处理器配置失败') }))
              .finally(() => {
                delete savingMap[targetVmId];
                endWrite?.();
                if (isStillOnTopo()) {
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
    }

    // Section: 频率调节 — 显式区分「自动调频」vs「指定目标频率」
    if (sec.titleEnShort === 'Freq') {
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
        const minVer = fieldObj.id === 'PerfCpuFreqCapMhz' ? '10.0' : '12.3';
        if (isVmVersionBelow(freqVm, minVer)) {
          return { disabled: true, reason: tf('需要虚拟机配置版本 {0} 或更高', minVer), tone: 'hard' };
        }
        if (fieldObj.id === 'PerfCpuFreqCapMhz') {
          if (!freqVmOff) return { disabled: true, reason: t('需要先关闭虚拟机'), tone: 'action' };
        } else if (!freqVmOffOrRunning) {
          return { disabled: true, reason: t('仅在虚拟机已关机或正在运行时可修改此项'), tone: 'action' };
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
                <div class="winui-switch ${ignF.value ? 'on' : ''}${ignLock.disabled ? ' disabled is-locked' : ''}" data-proc-field-id="${ignF.id}"${ignLock.disabled ? ' aria-disabled="true"' : ''}>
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
        const rev = document.getElementById('procGroupRevertBtn');
        const app = document.getElementById('procGroupApplyBtn');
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
        eppSlider.addEventListener('pointerdown', (e) => {
          if (e.button !== 0) return;
          e.preventDefault();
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
          appCtx.showNotice(tf('CPU 频率下限（{0} MHz）不能高于频率上限（{1} MHz）', minMhz, capMhz), 'error');
          return;
        }
        if (desMhz > 0 && capMhz > 0 && desMhz > capMhz) {
          appCtx.showNotice(tf('期望频率（{0} MHz）不能高于频率上限（{1} MHz）', desMhz, capMhz), 'error');
          return;
        }
        if (desMhz > 0 && minMhz > 0 && desMhz < minMhz) {
          appCtx.showNotice(tf('期望频率（{0} MHz）不能低于频率下限（{1} MHz）', desMhz, minMhz), 'error');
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
          const revBtn = document.getElementById('procGroupRevertBtn');
          const appBtn = document.getElementById('procGroupApplyBtn');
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
            .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存频率设置失败') }))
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

    // Standard processor field sections (Sections 4-9): Unified 68px single-row cards (破法 2)
    sec.fields.forEach((f) => {
      if (f.savedValue === undefined) f.savedValue = f.value;
    });
    const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);
    const syncSecActionBtns = () => {
      const dirty = isSecDirty();
      const activeVmId = appCtx.getVm()?.id;
      const saving = Boolean(activeVmId && appCtx.state._procSavingByVm?.[activeVmId]);
      const rev = document.getElementById('procGroupRevertBtn');
      const app = document.getElementById('procGroupApplyBtn');
      if (rev) rev.disabled = !dirty || saving;
      if (app) app.disabled = !dirty || saving;
    };

    const nonFullCount = sec.fields.filter((f) => f.kind !== 'choice').length;
    let halfIndex = 0;

    const buildTopologyPreviewHtml = () => {
      if (sec.titleEnShort !== 'Topology') return '';
      const countField = appCtx.getProcessorField('Count');
      const vcpu = Math.max(1, parseInt(countField?.value || '8', 10) || 8);
      const smtVal = appCtx.getProcessorField('SmtMode')?.value || 'Inherit';
      const maxPerNuma = Math.max(1, parseInt(appCtx.getProcessorField('MaxProcessorsPerNumaNode')?.value || '16', 10) || 16);
      const maxNumaPerSocket = Math.max(1, parseInt(appCtx.getProcessorField('MaxNumaNodesPerSocket')?.value || '1', 10) || 1);
      const maxPerL3Raw = parseInt(appCtx.getProcessorField('MaxProcessorCountPerL3')?.value || '0', 10) || 0;

      const numaCount = Math.ceil(vcpu / maxPerNuma);
      const socketCount = Math.ceil(numaCount / maxNumaPerSocket);
      const vpPerNode = Math.ceil(vcpu / numaCount);
      const l3PerNode = maxPerL3Raw > 0 ? Math.ceil(vpPerNode / maxPerL3Raw) : 1;
      const totalL3 = numaCount * l3PerNode;
      const coreDesc =
        smtVal === 'SingleThread'
          ? tf('{0} 核 {1} 线程', vcpu, vcpu)
          : smtVal === 'MultiThread'
          ? tf('{0} 核 {1} 线程', Math.max(1, Math.ceil(vcpu / 2)), vcpu)
          : tf('{0} vCPU（自动超线程）', vcpu);

      return `
        <div class="topo-preview-bar" id="topoPreviewBar">
          <span class="topo-preview-title">
            <span class="fi" style="font-size:14px;">&#xE950;</span>
            ${t('虚拟机拓扑预览')}
          </span>
          <div class="topo-preview-chips">
            <span class="topo-chip">${tf('{0} 路插槽', `<b>${socketCount}</b>`)}</span>
            <span class="topo-chip">${tf('{0} 个 NUMA（每节点 {1} 核）', `<b>${numaCount}</b>`, `<b>${vpPerNode}</b>`)}</span>
            <span class="topo-chip">${tf('{0} 个 L3', `<b>${totalL3}</b>`)}</span>
            <span class="topo-chip">${coreDesc}</span>
          </div>
        </div>
      `;
    };

    const syncTopologyPreview = () => {
      const bar = host.querySelector('#topoPreviewBar');
      if (!bar) return;
      const temp = document.createElement('div');
      temp.innerHTML = buildTopologyPreviewHtml();
      const next = temp.firstElementChild;
      if (next) bar.replaceWith(next);
    };

    const curProcVm = appCtx.getVm();
    const curProcStates = curProcVm?.id ? appCtx.state.procStatesByVm?.[curProcVm.id] : null;
    const hostArch = appCtx.resolveHostArchLower();
    const procVmNotOff = !appCtx.isVmPoweredOff(curProcVm);
    const curProcDetail = curProcVm?.id ? (appCtx.getVmDetail?.(curProcVm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[curProcVm.id] ?? null) : null;
    const getLocalFieldDisabledState = (f) => {
      const obs = appCtx.resolveObservationDisabled(curProcStates, f.id);
      if (obs) return { disabled: true, tip: obs.reason, tone: obs.tone };
      if (f.id === 'ApicMode' && hostArch.includes('arm')) {
        return { disabled: true, tip: t('当前宿主机架构不支持'), tone: 'hard' };
      }
      if (f.id === 'LpiMode' && hostArch && !hostArch.includes('arm')) {
        return { disabled: true, tip: t('当前宿主机架构不支持'), tone: 'hard' };
      }
      if (f.disabled) return { disabled: true, tip: f.disabledTip || '', tone: 'hard' };
      if (f.id === 'EnableHostResourceProtection') {
        if (!appCtx.isVmPoweredOffOrRunning(curProcVm)) {
          return { disabled: true, tip: t('仅在虚拟机已关机或正在运行时可修改此项'), tone: 'action' };
        }
      } else if (procVmNotOff) {
        return { disabled: true, tip: t('需要先关闭虚拟机'), tone: 'action' };
      }
      if (sec.titleEnShort === 'PerfMon') {
        const pmuOn = Boolean(appCtx.getProcessorField('EnablePerfmonPmu')?.value);
        if (!pmuOn && (f.id === 'EnablePerfmonPebs' || f.id === 'EnablePerfmonIpt')) {
          return { disabled: true, tip: t('需要先开启“硬件性能计数器（PMU）”'), tone: 'action' };
        }
      }
      if (sec.titleEnShort === 'Isolation') {
        const isoOn = Boolean(appCtx.getProcessorField('HardwareIsolationExtensionsEnabled')?.value);
        if (!isoOn && f.id === 'MaxHwIsolatedGuests') {
          return { disabled: true, tip: t('需要先开启“硬件隔离扩展”'), tone: 'action' };
        }
      }
      return { disabled: false, tip: '', tone: 'action' };
    };

    const getFieldDisabledState = (f) => {
      const cond = getVmFieldCondition(curProcVm, curProcDetail, `Processor.${f.id}`, () => {
        const local = getLocalFieldDisabledState(f);
        return { canModify: !local.disabled, reason: local.tip, isHardUnsupported: local.tone === 'hard' };
      });
      if (cond.source === 'server') {
        if (!cond.canModify) {
          return { disabled: true, tip: cond.reason, tone: cond.isHardUnsupported ? 'hard' : 'action' };
        }
        if (sec.titleEnShort === 'PerfMon') {
          const pmuOn = Boolean(appCtx.getProcessorField('EnablePerfmonPmu')?.value);
          if (!pmuOn && (f.id === 'EnablePerfmonPebs' || f.id === 'EnablePerfmonIpt')) {
            return { disabled: true, tip: t('需要先开启“硬件性能计数器（PMU）”'), tone: 'action' };
          }
        }
        if (sec.titleEnShort === 'Isolation') {
          const isoOn = Boolean(appCtx.getProcessorField('HardwareIsolationExtensionsEnabled')?.value);
          if (!isoOn && f.id === 'MaxHwIsolatedGuests') {
            return { disabled: true, tip: t('需要先开启“硬件隔离扩展”'), tone: 'action' };
          }
        }
        return { disabled: false, tip: '', tone: 'action' };
      }
      return getLocalFieldDisabledState(f);
    };
    const cardsHtml = sec.fields
      .map((f, idx) => {
        const { disabled: isDis, tip: disTip, tone: disTone } = getFieldDisabledState(f);
        const labelHtml = appCtx.renderSettingLabelHtml(t(f.title), t(f.desc), disTip, disTone || 'action');
        const disClass = isDis ? 'is-arch-disabled' : '';
        const disTitle = isDis && disTip ? `title="${appCtx.escapeHtmlText(disTip)}"` : '';
        if (f.kind === 'choice') {
          const colClass = f.options.length === 4 ? 'cols-4' : f.options.length === 3 ? 'cols-3' : '';
          const trackWidth = f.options.length === 4 ? 388 : 310;
          const pills = f.options
            .map(
              ([val, text]) =>
                `<button type="button" class="isa-pill-btn ${val === f.value ? 'active' : ''}" data-proc-pill-id="${f.id}" data-proc-pill-val="${val}" ${isDis ? 'disabled' : ''}>${t(text)}</button>`
            )
            .join('');
          return `
            <div class="isa-card uniform-1row span-2 ${disClass}" ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <div class="isa-pill-track ${colClass}" style="width:${trackWidth}px;flex-shrink:0;">
                  ${pills}
                </div>
              </div>
            </div>
          `;
        }
        halfIndex += 1;
        const spanClass = f.span2 || nonFullCount === 1 ? 'span-2' : '';
        if (f.kind === 'toggle') {
          return `
            <div class="isa-card uniform-1row ${spanClass} ${disClass}" ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <div class="winui-switch ${f.value ? 'on' : ''}${isDis ? ' disabled' : ''}" data-proc-field-id="${f.id}">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
          `;
        }
        if (f.kind === 'string') {
          return `
            <div class="isa-card uniform-1row span-2 ${disClass}" ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <input type="text" class="winui-textbox" style="width:310px;height:32px;flex-shrink:0;" value="${appCtx.escapeHtmlText(f.value)}" ${isDis ? 'disabled' : ''} />
              </div>
            </div>
          `;
        }
        if (f.id === 'PhysicalAddressWidth') {
          const formatAddrSize = (b) => {
            if (b <= 0) return '';
            if (b < 30 || b > 56) return t('无效位宽');
            if (b < 40) return `${2 ** (b - 30)} GB`;
            if (b < 50) return `${2 ** (b - 40)} TB`;
            return `${2 ** (b - 50)} PB`;
          };
          const addrVal = parseInt(f.value || '0', 10) || 0;
          const addrPos = addrVal <= 0 ? 0 : Math.max(1, Math.min(17, addrVal - 35));
          const addrRatio = (addrPos / 17).toFixed(4);
          const sizeStr = formatAddrSize(addrVal);
          const tipText = addrVal <= 0 ? t('自动') : tf('{0} 位（{1}）', addrVal, sizeStr);
          return `
            <div class="isa-card uniform-1row span-2 ${disClass}" data-addr-slider-card ${disTitle}>
              <div class="isa-card-row">
                ${labelHtml}
                <div
                  class="winui-energy-slider mode-fader thumb-slim-bar ${isDis ? 'is-disabled' : ''}"
                  id="procAddrWidthSlider"
                  style="--energy-ratio:${addrRatio};width:310px;flex-shrink:0;"
                  role="slider"
                  aria-valuemin="0"
                  aria-valuemax="17"
                  aria-valuenow="${addrPos}"
                  tabindex="${isDis ? '-1' : '0'}"
                >
                  <div class="winui-energy-tooltip" id="procAddrWidthTooltip">${tipText}</div>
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
          `;
        }
        return `
          <div class="isa-card uniform-1row ${spanClass} ${disClass}" data-stepper-idx="${idx}" ${disTitle}>
            <div class="isa-card-row">
              ${labelHtml}
              <div class="isa-num-box">
                <button type="button" class="isa-num-step" data-step-dir="-1" title="${t('减小')}" ${isDis ? 'disabled' : ''}>
                  <span class="fi" style="font-size:12px;">&#xE738;</span>
                </button>
                <input type="text" class="isa-num-input" value="${appCtx.escapeHtmlText(f.value)}" placeholder="${appCtx.escapeHtmlText(f.placeholder || '')}" ${isDis ? 'disabled' : ''} />
                <button type="button" class="isa-num-step" data-step-dir="1" title="${t('增大')}" ${isDis ? 'disabled' : ''}>
                  <span class="fi" style="font-size:12px;">&#xE710;</span>
                </button>
              </div>
            </div>
          </div>
        `;
      })
      .join('');

    host.innerHTML = `
      <div class="proc-group-stack">
        ${buildTopologyPreviewHtml()}
        <div class="isa-grid-2x2">${cardsHtml}</div>
      </div>
    `;
    appCtx.setPageTabsTrailingAction(
      `<button class="winui-btn" id="procGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="procGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('应用')}</button>`,
      null
    );

    host.querySelectorAll('[data-topo-uimode]').forEach((btn) => {
      btn.addEventListener('click', () => {
        appCtx.state.topologyUiMode = btn.getAttribute('data-topo-uimode');
        renderProcessorSection(host, sec);
        appCtx.bindSettingsHostControls(host);
      });
    });

    host.querySelectorAll('[data-proc-pill-id]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const procField = appCtx.getProcessorField(btn.getAttribute('data-proc-pill-id'));
        if (procField) {
          procField.value = btn.getAttribute('data-proc-pill-val');
          renderProcessorSection(host, sec);
          appCtx.bindSettingsHostControls(host);
        }
      });
    });

    const addrSlider = host.querySelector('#procAddrWidthSlider');
    if (addrSlider) {
      const addrField = appCtx.getProcessorField('PhysicalAddressWidth');
      const thumbEl = addrSlider.querySelector('.winui-energy-thumb');
      const addrTip = host.querySelector('#procAddrWidthTooltip');
      let dragging = false;
      let grabOffsetPx = 0;

      const formatAddrSize = (b) => {
        if (b <= 0) return '';
        if (b < 30 || b > 56) return t('无效位宽');
        if (b < 40) return `${2 ** (b - 30)} GB`;
        if (b < 50) return `${2 ** (b - 40)} TB`;
        return `${2 ** (b - 50)} PB`;
      };

      const applyAddrBits = (bits) => {
        const clean = bits <= 0 ? 0 : Math.max(36, Math.min(52, parseInt(bits, 10) || 0));
        if (addrField) addrField.value = clean <= 0 ? '' : String(clean);
        const pos = clean <= 0 ? 0 : Math.max(1, Math.min(17, clean - 35));
        addrSlider.style.setProperty('--energy-ratio', (pos / 17).toFixed(4));
        addrSlider.setAttribute('aria-valuenow', String(pos));

        const sizeStr = formatAddrSize(clean);
        if (addrTip) addrTip.textContent = clean <= 0 ? t('自动') : tf('{0} 位（{1}）', clean, sizeStr);
        syncSecActionBtns();
      };

      const updateFromX = (clientX) => {
        const rect = addrSlider.getBoundingClientRect();
        const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
        const usableW = Math.max(1, rect.width - thumbW);
        const x = clientX - rect.left - grabOffsetPx;
        const r = Math.max(0, Math.min(1, x / usableW));
        const pos = Math.round(r * 17);
        applyAddrBits(pos <= 0 ? 0 : 35 + pos);
      };

      addrSlider.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || addrSlider.classList.contains('is-disabled')) return;
        e.preventDefault();
        dragging = true;
        addrSlider.classList.add('is-dragging');
        const thumbRect = thumbEl?.getBoundingClientRect();
        if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
          grabOffsetPx = e.clientX - thumbRect.left;
        } else {
          grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
          updateFromX(e.clientX);
        }
        addrSlider.setPointerCapture(e.pointerId);
      });
      addrSlider.addEventListener('pointermove', (e) => {
        if (!dragging) return;
        updateFromX(e.clientX);
      });
      const endDrag = (e) => {
        if (!dragging) return;
        dragging = false;
        addrSlider.classList.remove('is-dragging');
        try {
          addrSlider.releasePointerCapture(e.pointerId);
        } catch {}
      };
      addrSlider.addEventListener('pointerup', endDrag);
      addrSlider.addEventListener('pointercancel', endDrag);
    }

    host.querySelectorAll('[data-stepper-idx]').forEach((card) => {
      const idx = Number(card.getAttribute('data-stepper-idx'));
      const field = sec.fields[idx];
      const input = card.querySelector('.isa-num-input');
      input?.addEventListener('input', () => {
        field.value = input.value;
        syncSecActionBtns();
        syncTopologyPreview();
        if (field.id === 'PerfCpuFreqDesiredMhz') {
          const isLocked = (parseInt(field.value || '0', 10) || 0) > 0;
          ['PerfCpuEnergyPerformancePreference', 'PerfCpuAutonomousActivityWindow'].forEach((depId) => {
            const depInput = host.querySelector(`[data-stepper-idx] input`) && sec.fields.findIndex((sf) => sf.id === depId);
            if (depInput >= 0) {
              const depCard = host.querySelector(`[data-stepper-idx="${depInput}"]`);
              if (depCard) {
                depCard.classList.toggle('is-arch-disabled', isLocked);
                depCard.title = isLocked ? t('仅在期望频率为空或 0（自主调频）时生效') : '';
                depCard.querySelectorAll('input, button[data-step-dir]').forEach((el) => {
                  el.disabled = isLocked;
                });
              }
            }
          });
        }
      });
      card.querySelectorAll('[data-step-dir]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const dir = Number(btn.getAttribute('data-step-dir'));
          const cur = parseInt(input.value || '0', 10) || 0;
          if (field.id === 'PhysicalAddressWidth' && dir < 0 && cur > 0 && cur <= (field.min ?? 36)) {
            input.value = '';
            field.value = '';
            syncSecActionBtns();
            return;
          }
          const step = field.id === 'PerfCpuAutonomousActivityWindow' ? 1 : (field.max >= 1000 ? 100 : 1);
          const next = Math.max(field.min ?? 0, Math.min(field.max ?? 99999, cur + dir * step));
          input.value = String(next);
          field.value = String(next);
          if (field.id === 'PerfCpuFreqDesiredMhz') {
            renderProcessorSection(host, sec);
            appCtx.bindSettingsHostControls(host);
            return;
          }
          syncSecActionBtns();
          syncTopologyPreview();
        });
      });
    });

    host.querySelectorAll('[data-proc-field-id]').forEach((sw) => {
      sw.addEventListener('click', () => {
        const fid = sw.getAttribute('data-proc-field-id');
        setTimeout(() => {
          if (fid === 'EnablePerfmonPmu' || fid === 'HardwareIsolationExtensionsEnabled') {
            renderProcessorSection(host, sec);
            appCtx.bindSettingsHostControls(host);
          } else {
            syncSecActionBtns();
          }
        }, 0);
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
        const revBtn = document.getElementById('procGroupRevertBtn');
        const appBtn = document.getElementById('procGroupApplyBtn');
        if (revBtn) revBtn.disabled = true;
        if (appBtn) appBtn.disabled = true;
        const submitted = Object.fromEntries(sec.fields.map((f) => [f.id, f.value]));
        const endWrite = appCtx.beginVmWrite?.(targetVmId);
        const isStillOnSec = () =>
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
          .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存处理器配置失败') }))
          .finally(() => {
            delete savingMap[targetVmId];
            endWrite?.();
            if (isStillOnSec()) syncSecActionBtns();
          });
        return;
      }
      sec.fields.forEach((f) => {
        f.savedValue = f.value;
      });
      if (sec === PROCESSOR_SECTIONS[2] && curVm?.id) {
        const nextIsa = {
          nested: Boolean(appCtx.getProcessorField('ExposeVirtualizationExtensions')?.value),
          legacyOs: Boolean(appCtx.getProcessorField('CompatibilityForOlderOperatingSystemsEnabled')?.value),
          migrationEnabled: Boolean(appCtx.getProcessorField('CompatibilityForMigrationEnabled')?.value),
          migrationMode: String(appCtx.getProcessorField('CompatibilityForMigrationMode')?.value || 'MinimumFeatureSet'),
          cpuBrand: String(appCtx.getProcessorField('CpuBrandString')?.value || '')
        };
        appCtx.state.isaByVm[curVm.id] = { saved: { ...nextIsa }, draft: { ...nextIsa } };
      }
      syncSecActionBtns();
      appCtx.showNotice(t('已应用'));
    });
  }

  Object.assign(appCtx, {
    renderProcessorSection
  });
}
