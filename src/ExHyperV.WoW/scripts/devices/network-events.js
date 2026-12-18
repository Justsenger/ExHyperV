import { editVlanId, invalidVlanText } from './network-vlan-input.js';
import { formatNicMac, getActiveHostSwitches, getVmGeneration, normalizeStaticMac, suggestStaticMac } from './network-inventory.js';
import {
  NIC_STEPPED_SLIDER_SPECS,
  buildNicSriovBandwidthBannerHtml,
  buildNicSriovSecurityBannerHtml,
  buildNicVlanContextInfobarHtml,
  formatNicSteppedSliderDisplay,
  normalizeNicPolicyTab
} from './network-policy-view.js';
import { bindSteppedEnergySlider, getSteppedStopPos } from './shared.js';
import { t, tf } from '../i18n.js';
import { isVmPoweredOff, isVmPoweredOffOrRunning } from '../vm-state.js';

function bindNicEvents(host, adapters, state, vm, rerender, renderDashboardSummary, showNotice, onDraftMutate = null, ctx = {}) {
  host.querySelectorAll?.('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });

  host.querySelectorAll?.('[data-nic-head-click]').forEach((hdr) => {
    hdr.addEventListener('click', () => {
      const idx = Number(hdr.getAttribute('data-nic-head-click'));
      const target = adapters[idx];
      if (!target) return;
      target.expanded = !target.expanded;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-chevron]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const idx = Number(btn.getAttribute('data-nic-chevron'));
      const target = adapters[idx];
      if (!target) return;
      target.expanded = !target.expanded;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-open-policy]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-nic-open-policy'));
      const target = adapters[idx];
      if (!target) return;
      state.nicEditTargetId = target.id;
      state.nicPolicyDraft = structuredClone(target);
      state.nicPolicyDraftVmId = vm.id;
      state.nicPolicyTab = 'connection';
      state.nicMode = 'policy';
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-policy-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const nextTab = btn.getAttribute('data-nic-policy-tab');
      if (!nextTab) return;
      state.nicPolicyTab = normalizeNicPolicyTab(nextTab);
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-switch-select]').forEach((sel) => {
    sel.addEventListener('change', (e) => {
      const idx = Number(sel.getAttribute('data-nic-switch-select'));
      const target = adapters[idx];
      if (!target) return;
      const val = e.target.value;
      if (val === '__disconnected__') {
        target.isConnected = false;
        target.switchId = '';
      } else {
        const activeSwitches = getActiveHostSwitches(state);
        const nextSw = activeSwitches.find((s) => s.name === val);
        target.isConnected = true;
        target.switchId = nextSw?.id || (target.switchName === val ? target.switchId : '') || '';
        target.switchName = val;
        if (!ctx.isLive && (!target.ipv4 || target.ipv4.length === 0)) {
          target.ipv4 = val.includes('External') ? ['192.168.1.128'] : ['172.24.118.94'];
          target.ipv6 = ['fe80::215:5dff:fe01:2a0b'];
        }
      }
      if (!ctx.isLive) renderDashboardSummary?.();
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-static-mac-toggle]').forEach((sw) => {
    sw.addEventListener('click', () => {
      if (!isVmPoweredOff(vm) || sw.classList.contains('disabled') || sw.classList.contains('is-locked') || sw.getAttribute('aria-disabled') === 'true') return;
      const idx = Number(sw.getAttribute('data-nic-static-mac-toggle'));
      const target = adapters[idx];
      if (!target) return;
      target.isStaticMac = !target.isStaticMac;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-mac-input]').forEach((inp) => {
    inp.addEventListener('input', (e) => {
      const idx = Number(inp.getAttribute('data-nic-mac-input'));
      const target = adapters[idx];
      if (target) {
        target.macAddress = e.target.value;
        onDraftMutate?.();
      }
    });
    inp.addEventListener('change', (e) => {
      const idx = Number(inp.getAttribute('data-nic-mac-input'));
      const target = adapters[idx];
      if (!target) return;
      const cleanMac = String(e.target.value || '').replace(/[^0-9A-Fa-f]/g, '');
      if (cleanMac.length === 12) {
        const formatted = formatNicMac(cleanMac);
        target.macAddress = formatted;
        e.target.value = formatted;
        e.target.closest('.isa-card-row')?.querySelector('[data-copy]')?.setAttribute('data-copy', formatted);
        onDraftMutate?.();
      }
    });
  });

  host.querySelectorAll('[data-nic-vlan-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, mode] = (btn.getAttribute('data-nic-vlan-mode') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !mode) return;
      target.vlanMode = mode;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-pvlan-role]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, role] = (btn.getAttribute('data-nic-pvlan-role') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !role) return;
      target.pvlanMode = role;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-field]').forEach((inp) => {
    inp.addEventListener('input', (e) => {
      const [idxStr, field] = (inp.getAttribute('data-nic-field') || '').split(':');
      const idx = Number(idxStr);
      const target = adapters[idx];
      if (!target || !field) return;
      target[field] = inp.type === 'number' ? Number(e.target.value) || 0 : e.target.value;

      if (field === 'trunkAllowedVlans') {
        const warnHost = host.querySelector(`[data-nic-vlan-warn="${idx}"]`);
        if (warnHost) {
          const html = buildNicVlanContextInfobarHtml(target);
          warnHost.innerHTML = html;
          warnHost.hidden = !html;
        }
      }
      onDraftMutate?.();
    });
  });

  const updateNicSliderVisual = (keyStr, rawVal, min, max, syncInput = true) => {
    const [idxStr, field] = (keyStr || '').split(':');
    const target = adapters[Number(idxStr)];
    if (!target || !field) return;
    const clamped = Math.max(min, Math.min(max, parseInt(rawVal || '0', 10) || min));
    if (syncInput) editVlanId(target, field, String(clamped));
    const ratio = (clamped - min) / Math.max(1, max - min);
    const sliderEl = host.querySelector(`[data-nic-slider="${keyStr}"]`);
    if (sliderEl) {
      sliderEl.style.setProperty('--energy-ratio', ratio.toFixed(4));
      sliderEl.setAttribute('aria-valuenow', String(clamped));
    }
    const tipEl = host.querySelector(`[data-nic-slider-tooltip="${keyStr}"]`);
    if (tipEl) tipEl.textContent = `VLAN ${clamped}`;
    if (syncInput) {
      const inpEl = host.querySelector(`[data-nic-slider-input="${keyStr}"]`);
      if (inpEl) {
        inpEl.removeAttribute('aria-invalid');
        inpEl.style.color = '';
        inpEl.value = String(clamped);
        inpEl.style.width = `${Math.max(1.8, String(clamped).length + 0.5)}ch`;
      }
    }
    onDraftMutate?.();
  };

  host.querySelectorAll('[data-nic-slider]').forEach((sliderEl) => {
    const keyStr = sliderEl.getAttribute('data-nic-slider');
    const min = Number(sliderEl.getAttribute('data-min')) || 1;
    const max = Number(sliderEl.getAttribute('data-max')) || 4094;
    const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
    let dragging = false;
    let grabOffsetPx = 0;

    const updateFromClientX = (clientX) => {
      const rect = sliderEl.getBoundingClientRect();
      const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
      const usableW = Math.max(1, rect.width - thumbW);
      const x = clientX - rect.left - grabOffsetPx;
      const r = Math.max(0, Math.min(1, x / usableW));
      const next = Math.round(min + r * (max - min));
      updateNicSliderVisual(keyStr, next, min, max, true);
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

    sliderEl.addEventListener('keydown', (e) => {
      const cur = Number(sliderEl.getAttribute('aria-valuenow')) || min;
      let delta = 0;
      if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') delta = -1;
      else if (e.key === 'ArrowRight' || e.key === 'ArrowUp') delta = 1;
      else if (e.key === 'PageDown') delta = -10;
      else if (e.key === 'PageUp') delta = 10;
      else if (e.key === 'Home') {
        e.preventDefault();
        updateNicSliderVisual(keyStr, min, min, max, true);
        return;
      } else if (e.key === 'End') {
        e.preventDefault();
        updateNicSliderVisual(keyStr, max, min, max, true);
        return;
      }
      if (delta !== 0) {
        e.preventDefault();
        updateNicSliderVisual(keyStr, cur + delta, min, max, true);
      }
    });
  });

  host.querySelectorAll('[data-nic-slider-input]').forEach((inp) => {
    const keyStr = inp.getAttribute('data-nic-slider-input');
    const sliderEl = host.querySelector(`[data-nic-slider="${keyStr}"]`);
    const min = Number(sliderEl?.getAttribute('data-min')) || 1;
    const max = Number(sliderEl?.getAttribute('data-max')) || 4094;
    const [idx, field] = keyStr.split(':');
    const draft = adapters[Number(idx)];
    if (!draft) return;
    const update = (sync) => {
      inp.style.width = `${Math.max(1.8, inp.value.length + 0.5)}ch`;
      if (!editVlanId(draft, field, inp.value)) {
        inp.setAttribute('aria-invalid', 'true');
        inp.style.color = 'var(--error, #e04b39)';
        onDraftMutate?.();
        return;
      }
      inp.removeAttribute('aria-invalid');
      inp.style.color = '';
      updateNicSliderVisual(keyStr, draft[field], min, max, sync);
    };
    const invalid = invalidVlanText(draft, field);
    if (invalid !== undefined) {
      inp.value = invalid;
      update(false);
    }
    inp.addEventListener('input', () => update(false));
    inp.addEventListener('change', () => update(true));
  });

  host.querySelectorAll('[data-nic-stepped-card]').forEach((cardEl) => {
    const [idxStr, field] = (cardEl.getAttribute('data-nic-stepped-card') || '').split(':');
    const idx = Number(idxStr);
    const target = adapters[idx];
    const spec = NIC_STEPPED_SLIDER_SPECS[field];
    if (!target || !spec) return;
    const sliderEl = cardEl.querySelector(`#nicSteppedSlider-${field}-${idx}`);
    const tipEl = cardEl.querySelector(`#nicSteppedTooltip-${field}-${idx}`);
    const inpEl = cardEl.querySelector(`[data-nic-stepped-input="${idx}:${field}"]`);

    const syncSteppedVisual = (rawVal, syncInput = true) => {
      const { val, tooltipText } = formatNicSteppedSliderDisplay(field, rawVal);
      target[field] = val;
      if (sliderEl) {
        const stopPos = getSteppedStopPos(spec.stops, val);
        sliderEl.style.setProperty('--energy-ratio', (stopPos / Math.max(1, spec.stops.length - 1)).toFixed(4));
        sliderEl.setAttribute('aria-valuenow', String(Math.round(stopPos)));
      }
      if (tipEl) tipEl.textContent = tooltipText;
      if (syncInput && inpEl) {
        inpEl.value = String(val);
        inpEl.style.width = `${Math.max(1.8, String(val).length + 0.5)}ch`;
      }
      if (field === 'bandwidthLimitMbps') {
        const warnHost = host.querySelector?.(`[data-nic-sriov-bw-warn="${idx}"]`);
        if (warnHost) {
          const html = buildNicSriovBandwidthBannerHtml(target);
          warnHost.innerHTML = html;
          warnHost.hidden = !html;
        }
      } else if (field === 'stormLimit') {
        const warnHost = host.querySelector?.(`[data-nic-sriov-sec-warn="${idx}"]`);
        if (warnHost) {
          const html = buildNicSriovSecurityBannerHtml(target);
          warnHost.innerHTML = html;
          warnHost.hidden = !html;
        }
      }
      onDraftMutate?.();
    };

    bindSteppedEnergySlider(sliderEl, {
      count: spec.stops.length,
      onStep: (stepIdx) => {
        syncSteppedVisual(spec.stops[stepIdx], true);
      }
    });

    const isBandwidthField = field === 'bandwidthLimitMbps';
    inpEl?.addEventListener('input', () => {
      inpEl.style.width = `${Math.max(1.8, (inpEl.value || '0').length + 0.5)}ch`;
      const raw = inpEl.value.trim();
      if (isBandwidthField) {
        if (/^\d+(?:\.\d*)?$/.test(raw)) {
          const parsed = parseFloat(raw);
          if (Number.isFinite(parsed)) syncSteppedVisual(parsed, false);
        }
      } else if (/^\d+$/.test(raw)) {
        syncSteppedVisual(parseInt(raw, 10), false);
      }
    });

    inpEl?.addEventListener('change', () => {
      const raw = inpEl.value.trim();
      const parsed = isBandwidthField
        ? (/^\d+(?:\.\d+)?$/.test(raw) ? parseFloat(raw) : 0)
        : (/^\d+$/.test(raw) ? parseInt(raw, 10) : 0);
      syncSteppedVisual(Number.isFinite(parsed) ? parsed : 0, true);
    });
  });

  host.querySelectorAll('[data-nic-toggle]').forEach((sw) => {
    sw.addEventListener('click', () => {
      if (!isVmPoweredOffOrRunning(vm) || sw.classList.contains('disabled') || sw.classList.contains('is-locked') || sw.getAttribute('aria-disabled') === 'true') return;
      const [idxStr, key] = (sw.getAttribute('data-nic-toggle') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !key) return;
      if (target.isLegacy && (key === 'sriovEnabled' || key === 'teamingAllowed')) {
        return;
      }
      target[key] = !target[key];
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-mirror-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (btn.disabled || !isVmPoweredOffOrRunning(vm)) return;
      const [idxStr, mode] = (btn.getAttribute('data-nic-mirror-mode') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !mode) return;
      target.monitorMode = mode;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      if (btn.disabled) return;
      const idx = Number(btn.getAttribute('data-nic-remove'));
      const target = adapters[idx];
      if (!target) return;
      const needsOff = getVmGeneration(state, vm) === 1 || Boolean(target.isLegacy);
      if (needsOff ? !isVmPoweredOff(vm) : !isVmPoweredOffOrRunning(vm)) {
        showNotice?.(needsOff ? t('请先关闭虚拟机') : t('虚拟机处于关机或运行状态时才能移除网卡'), 'warning');
        return;
      }
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevAdaptersRef = vm.adapters;
          await ctx.serverAdapter.removeNetworkAdapter(vm.id, target);
          if (vm.adapters === prevAdaptersRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(tf('已移除网卡“{0}”', target.name || t('网络适配器')));
        } catch (err) {
          btn.disabled = false;
          showNotice({ summary: tf('无法移除网卡“{0}”', target.name), detail: err?.message }, 'error');
        }
        return;
      }
      const removed = adapters.splice(idx, 1)[0];
      if (adapters.length === 0) state.nicScenario = 'empty';
      else if (adapters.length === 1) state.nicScenario = 'single';
      renderDashboardSummary?.();
      rerender();
      showNotice(tf('已移除网卡“{0}”', removed?.name || t('网络适配器')));
    });
  });

  // Open Guided Add Sub-view when clicking [+ 添加网卡]
  host.querySelector?.('#nicAddAdapterBtn')?.addEventListener('click', () => {
    const curGen = getVmGeneration(state, vm);
    if (curGen === 1 ? !isVmPoweredOff(vm) : !isVmPoweredOffOrRunning(vm)) return;
    const activeSwitches = getActiveHostSwitches(state);
    state.nicAddForm = {
      isLegacy: false,
      targetSwitch: activeSwitches.length > 0 ? activeSwitches[0].name : '__disconnected__',
      isStaticMac: false,
      staticMac: '',
      macExample: suggestStaticMac(adapters)
    };
    state.nicMode = 'add';
    rerender();
  });

  // Guided Add Sub-view Controls
  host.querySelector?.('#nicAddLegacySwitch')?.addEventListener('click', () => {
    const vmGen = getVmGeneration(state, vm);
    if (vmGen === 2 || !isVmPoweredOff(vm)) return;
    state.nicAddForm.isLegacy = !state.nicAddForm.isLegacy;
    rerender();
  });

  host.querySelector?.('#nicAddSwitchSelect')?.addEventListener('change', (e) => {
    state.nicAddForm.targetSwitch = e.target.value || '__disconnected__';
    rerender();
  });

  host.querySelector?.('#nicAddStaticMacSwitch')?.addEventListener('click', () => {
    if (!isVmPoweredOff(vm)) return;
    state.nicAddForm.isStaticMac = !state.nicAddForm.isStaticMac;
    rerender();
  });

  const nicAddMacInputEl = host.querySelector?.('#nicAddMacInput');
  nicAddMacInputEl?.addEventListener('input', (e) => {
    state.nicAddForm.staticMac = e.target.value;
  });
  nicAddMacInputEl?.addEventListener('change', (e) => {
    const normalized = normalizeStaticMac(e.target.value);
    if (normalized) {
      const formatted = formatNicMac(normalized);
      state.nicAddForm.staticMac = formatted;
      e.target.value = formatted;
    }
  });

  if (typeof document !== 'undefined') {
    document.getElementById('nicAddCancelBtn')?.addEventListener('click', () => {
      state.nicMode = 'list';
      rerender();
    });

    document.getElementById('nicAddConfirmBtn')?.addEventListener('click', async () => {
    const curGen = getVmGeneration(state, vm);
    const canAddNow = curGen === 1 ? isVmPoweredOff(vm) : isVmPoweredOffOrRunning(vm);
    if (!canAddNow) {
      showNotice?.(curGen === 1 ? t('请先关闭虚拟机') : t('虚拟机处于关机或运行状态时才能添加网卡'), 'warning');
      return;
    }
    const form = state.nicAddForm || {};
    const nextNum = adapters.length + 1;
    const hexTail = (10 + nextNum).toString(16).toUpperCase().padStart(2, '0');
    const activeSwitches = getActiveHostSwitches(state);
    const isConnected = activeSwitches.length > 0 && form.targetSwitch !== '__disconnected__';
    const switchName = isConnected ? form.targetSwitch || activeSwitches[0].name : '';
    const useStaticMac = isVmPoweredOff(vm) && Boolean(form.isStaticMac);
    let macAddr = `00:15:5D:01:2A:${hexTail}`;
    if (useStaticMac) {
      const normalizedMac = normalizeStaticMac(form.staticMac);
      if (!normalizedMac) {
        const example = form.macExample !== undefined ? form.macExample : suggestStaticMac(adapters);
        showNotice?.(
          example
            ? tf('静态 MAC 地址须为 12 位十六进制字符，例如 {0}', example)
            : t('静态 MAC 地址须为 12 位十六进制字符'),
          'warning'
        );
        return;
      }
      macAddr = formatNicMac(normalizedMac);
      form.staticMac = macAddr;
    }
    const isLegacy = getVmGeneration(state, vm) === 1 && isVmPoweredOff(vm) && Boolean(form.isLegacy);
    if (ctx.isLive && ctx.serverAdapter) {
      const addBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('nicAddConfirmBtn'));
      if (addBtn) addBtn.disabled = true;
      try {
        const targetSw = isConnected ? activeSwitches.find((s) => s.name === switchName) : null;
        const connectedLive = Boolean(isConnected && targetSw?.id);
        const prevAdaptersRef = vm.adapters;
        await ctx.serverAdapter.addNetworkAdapter(vm.id, {
          switchId: targetSw?.id || null,
          isConnected: connectedLive,
          staticMacAddress: useStaticMac ? macAddr : null,
          isLegacy
        });
        state.nicMode = 'list';
        if (vm.adapters === prevAdaptersRef) await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.(
          connectedLive
            ? tf('已为“{0}”添加网卡并连接到“{1}”', vm.name, targetSw.name || switchName)
            : tf('已为“{0}”添加网卡，尚未连接到虚拟交换机', vm.name)
        );
      } catch (err) {
        if (addBtn) addBtn.disabled = false;
        showNotice?.({ summary: tf('无法为“{0}”添加网卡', vm.name), detail: err?.message }, 'error');
      }
      return;
    }
    const baseName = t('网络适配器');

    adapters.forEach((a) => {
      a.expanded = false;
    });

    const created = {
      id: `nic-${Date.now()}`,
      name: nextNum === 1 ? baseName : `${baseName} ${nextNum}`,
      isLegacy,
      isConnected,
      switchName: isConnected ? switchName : '',
      macAddress: macAddr,
      isStaticMac: useStaticMac,
      ipv4: isConnected ? [switchName.includes('External') ? `192.168.1.${127 + nextNum}` : `172.24.118.${93 + nextNum}`] : [],
      ipv6: isConnected ? [`fe80::215:5dff:fe01:2a${hexTail.toLowerCase()}`] : [],
      vlanMode: 'Off',
      accessVlanId: 20,
      nativeVlanId: 1,
      trunkAllowedVlans: '10, 20, 30-40',
      pvlanMode: 'Isolated',
      pvlanPrimaryId: 100,
      pvlanSecondaryId: 101,
      bandwidthLimitMbps: 0,
      stormLimit: 0,
      macSpoofing: false,
      dhcpGuard: false,
      routerGuard: false,
      teamingAllowed: false,
      monitorMode: 'None',
      vmqEnabled: !isLegacy,
      sriovEnabled: false,
      ipsecOffloadEnabled: !isLegacy,
      expanded: true,
      activeSubTab: 'connection',
      advDrawerOpen: false
    };

    adapters.push(created);
    state.nicScenario = adapters.length > 1 ? 'multi' : 'single';
    state.nicEditTargetId = created.id;
    state.nicMode = 'list';
    renderDashboardSummary?.();
    rerender();
    showNotice?.(
      isConnected
        ? tf('已为“{0}”添加网卡并连接到“{1}”', vm.name, created.switchName)
        : tf('已为“{0}”添加网卡，尚未连接到虚拟交换机', vm.name)
    );
    });
  }
}

export { bindNicEvents };
