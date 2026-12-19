import { bindSliderKeys } from './slider-keys.js';
import { renderProcessorAffinity } from './vm-settings-processor-affinity.js';
import { renderProcessorFrequency } from './vm-settings-processor-frequency.js';
import { renderProcessorInstructionSets } from './vm-settings-processor-isa.js';
import { renderProcessorTopology } from './vm-settings-processor-topology.js';
import { t, tf } from '../i18n.js';
import { PROCESSOR_SECTIONS, formatVmSummaryConfigText } from '../ui-design-data.js';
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
            runningScheduler: appCtx.serverAdapter?.state?.liveHostSnapshot?.runningScheduler ?? null,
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
                    appCtx.showNotice(err, 'error', { fallback: t('保存 CPU 设置失败') });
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
      return renderProcessorAffinity({ appCtx, host, sec });
    }

    // Section 3: 指令集能力 (Candidates A / B / C / Original)
    if (sec === PROCESSOR_SECTIONS[2] && appCtx.state.isaVariant !== 'original-5cards') {
      return renderProcessorInstructionSets({ appCtx, host, renderProcessorSection, sec });
    }

    // Section 5: 处理器拓扑 — 意图驱动拓扑划分交互 vs 原始 WMI 除数输入
    if (sec.titleEnShort === 'Topology') {
      return renderProcessorTopology({ sec, appCtx, host, renderProcessorSection });
    }

    // Section: 频率调节 — 显式区分「自动调频」vs「指定目标频率」
    if (sec.titleEnShort === 'Freq') {
      return renderProcessorFrequency({ sec, appCtx, host, renderProcessorSection });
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
      const rev = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupRevertBtn'));
      const app = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupApplyBtn'));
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
          return { disabled: true, tip: t('虚拟机处于关机或运行状态时才能修改此项'), tone: 'action' };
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

      bindSliderKeys(addrSlider, pos => applyAddrBits(pos <= 0 ? 0 : 35 + pos));
      addrSlider.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || addrSlider.classList.contains('is-disabled')) return;
        e.preventDefault();
        addrSlider.focus({ preventScroll: true });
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
        const revBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupRevertBtn'));
        const appBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupApplyBtn'));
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
          .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存 CPU 设置失败') }))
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
