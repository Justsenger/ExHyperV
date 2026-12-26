import { openHostFsPicker } from '../host-fs-picker.js';
import { selectVmAddMedia } from './vm-add-media.js';
import { diskStops, diskRatio, diskAtRatio, diskAtKey, capacityAtKey } from './vm-add-capacity.js';
import { t } from '../i18n.js';
import { OS_TYPES } from '../ui-design-data.js';

const invalidAmounts = new WeakMap();

export function showMissingVmLocation(appCtx) {
  if (!appCtx.state.vmAddConfigExpanded) {
    appCtx.state.vmAddConfigExpanded = true;
    appCtx.renderVmAddView();
  }
  appCtx.showNotice(appCtx.state.vmAddDraft.manualPathEdited
    ? t('请填写虚拟机存放位置') : t('找不到宿主机上的默认虚拟机目录'), 'warning');
  const input = /** @type {HTMLInputElement | null} */ (document.getElementById('vmAddPath'));
  input?.focus();
  input?.select();
}

export function bindVmAddEvents({
  appCtx,
  syncVmAddVisibility,
  d,
  parseSourceFile,
  renderVmAddView,
  root,
  hostCpuMax,
  hostMemMaxGb,
  liveSwitchList,
  normalizeVmAddConstraints,
  isGen2,
  isSbLockedByIsolation,
  isTpmLockedByIsolation,
  unattendOpts
}) {
  const closeAdd = () => {
    if (appCtx.state.vmAddStep === 3 && appCtx.state.vmAddCreate?.status === 'creating') {
      appCtx.requestVmCreationCancel();
      return;
    }
    appCtx.cancelVmAddCreation();
    appCtx.state.vmAddOpen = false;
    syncVmAddVisibility();
  };
  document.getElementById('vmAddCloseBtn')?.addEventListener('click', closeAdd);
  document.getElementById('vmAddCancel')?.addEventListener('click', closeAdd);

  document.getElementById('vmBasicBrowseBtn')?.addEventListener('click', async () => {
    if (appCtx.serverAdapter.isLive) {
      const picked = await openHostFsPicker({
        client: appCtx.serverAdapter.client,
        title: t('选择安装媒介（.iso / .vhd / .vhdx）'),
        mode: 'file',
        ext: '.iso,.vhd,.vhdx',
        initialPath: d.path || appCtx.resolveAppDefaultVmPath()
      });
      if (!picked) return;
      await parseSourceFile(picked);
      renderVmAddView();
      return;
    }
    await parseSourceFile('D:\\ISOs\\Win11_24H2_ARM64.iso');
    renderVmAddView();
  });
  root.querySelectorAll('[data-vm-skip]').forEach((btn) => {
    btn.addEventListener('click', () => {
      appCtx.cancelVmAddCreation();
      selectVmAddMedia(d, 'empty', '');
      appCtx.state.vmAddLiveProbe = null;
      appCtx.state.vmAddError = '';
      appCtx.state.vmAddStep = 2;
      appCtx.state.vmAddConfigExpanded = false;
      renderVmAddView();
    });
  });
  root.querySelectorAll('[data-vmadd-back-step1]').forEach((btn) => {
    btn.addEventListener('click', () => {
      appCtx.cancelVmAddCreation(1);
      appCtx.state.vmAddError = '';
      renderVmAddView();
    });
  });
  root.querySelectorAll('[data-vmadd-back-step2]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (appCtx.state.vmAddCreate?.partialCreation || appCtx.state.vmAddCreate?.status === 'creating') return;
      appCtx.cancelVmAddCreation(2);
      appCtx.state.vmAddError = '';
      if (appCtx.serverAdapter.isLive && d.sourceKind === 'iso' && d.isoPath) {
        appCtx.triggerLiveInstallMediaProbe(d.isoPath, d.generation);
      }
      renderVmAddView();
    });
  });
  document.getElementById('vmAddToggleAdv')?.addEventListener('click', () => {
    appCtx.state.vmAddConfigExpanded = !appCtx.state.vmAddConfigExpanded;
    renderVmAddView();
  });
  const invalid = invalidAmounts.get(d) ?? new Map();
  invalidAmounts.set(d, invalid);
  const syncAmounts = () => {
    const next = /** @type {HTMLButtonElement | null} */ (document.getElementById('vmAddSubmit'));
    if (!next) return;
    const error = !!root.querySelector('[data-vm-energy-input][aria-invalid="true"]');
    next.disabled = error || (appCtx.serverAdapter.isLive && Boolean(appCtx.state.vmAddLiveOptionsPending));
    const banner = document.getElementById('vmAddUnattendErrorBanner');
    const text = document.getElementById('vmAddUnattendErrorText');
    const message = t('请输入有效范围内的整数。');
    if (banner && text && (error || text.textContent === message)) {
      banner.hidden = !error;
      banner.classList.remove('is-error');
      banner.classList.add('is-warning');
      text.textContent = error ? message : '';
    }
  };
  const bindBarSlider = (id, min, max, stepSize, onVal, unit = '') => {
    const el = root.querySelector(`[data-vm-bar-slider="${id}"]`);
    const inputEl = root.querySelector(`[data-vm-energy-input="${id}"]`);
    const tipEl = root.querySelector(`[data-vm-energy-tooltip="${id}"]`);
    if (!el) return;
    const isDisk = id === 'disk';
    let currentVal = isDisk ? d.diskSizeGb : Number(el.getAttribute('aria-valuenow')) || min;
    const syncInputReadout = (val) => {
      if (!inputEl) return;
      invalid.delete(id);
      inputEl.removeAttribute('aria-invalid');
      syncAmounts();
      inputEl.value = String(val);
      inputEl.style.width = `${Math.max(2, String(val).length + 0.5)}ch`;
    };
    const syncUi = (val, keepTypedInput = false) => {
      const clamped = isDisk ? Math.max(min, Math.round(val)) : Math.max(min, Math.min(max, Math.round(val / stepSize) * stepSize));
      currentVal = clamped;
      const ratio = isDisk ? diskRatio(clamped) : max <= min ? 0 : (clamped - min) / (max - min);
      el.style.setProperty('--energy-ratio', ratio.toFixed(4));
      el.setAttribute('aria-valuenow', String(Math.min(max, clamped)));
      el.setAttribute('aria-valuetext', unit ? `${clamped} ${unit}` : String(clamped));
      if (tipEl) tipEl.textContent = unit ? `${clamped} ${unit}` : String(clamped);
      if (!keepTypedInput) syncInputReadout(clamped);
      onVal(clamped);
    };
    const updateFromClientX = (clientX) => {
      const rect = el.getBoundingClientRect();
      const pad = 7;
      const usable = Math.max(1, rect.width - pad * 2);
      const ratio = Math.max(0, Math.min(1, (clientX - rect.left - pad) / usable));
      syncUi(isDisk ? diskAtRatio(ratio) : min + ratio * (max - min), false);
    };
    el.addEventListener('keydown', (e) => {
      if (e.altKey || e.ctrlKey || e.metaKey) return;
      if (el.classList.contains('is-disabled')) return;
      const next = isDisk ? diskAtKey(currentVal, e.key) : capacityAtKey(currentVal, e.key, min, max, stepSize);
      if (next === undefined) return;
      e.preventDefault();
      syncUi(next);
    });
    el.addEventListener('pointerdown', (e) => {
      if (el.classList.contains('is-disabled')) return;
      e.preventDefault();
      el.focus({ preventScroll: true });
      el.setPointerCapture(e.pointerId);
      el.classList.add('is-dragging');
      updateFromClientX(e.clientX);
      const onMove = (ev) => updateFromClientX(ev.clientX);
      const onUp = () => {
        el.classList.remove('is-dragging');
        el.removeEventListener('pointermove', onMove);
        el.removeEventListener('pointerup', onUp);
        el.removeEventListener('pointercancel', onUp);
      };
      el.addEventListener('pointermove', onMove);
      el.addEventListener('pointerup', onUp);
      el.addEventListener('pointercancel', onUp);
    });
    if (!inputEl) { invalid.delete(id); return; }
    const validate = () => {
      const raw = inputEl.value;
      const value = Number(raw);
      const valid = /^\d+$/.test(raw) && value >= min && (isDisk || value <= max);
      inputEl.style.width = `${Math.max(2, raw.length + 0.5)}ch`;
      inputEl.setAttribute('aria-invalid', String(!valid));
      if (valid) { invalid.delete(id); syncUi(value, true); }
      else invalid.set(id, raw);
      syncAmounts();
    };
    if (invalid.has(id)) { inputEl.value = invalid.get(id); validate(); }
    inputEl.addEventListener('focus', () => inputEl.select());
    inputEl.addEventListener('input', validate);
    inputEl?.addEventListener('blur', () => {
      if (!invalid.has(id)) syncInputReadout(currentVal);
    });
    inputEl?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        el.focus();
      }
    });
  };
  bindBarSlider('cpu', 1, hostCpuMax, 1, (v) => { d.cpuCount = v; }, t('核'));
  bindBarSlider('mem', 1, hostMemMaxGb, 1, (v) => { d.memoryGb = v; d.memoryEdited = true; }, 'GB');
  bindBarSlider('disk', diskStops[0], diskStops.at(-1), 1, (v) => { d.diskSizeGb = v; }, 'GiB');
  document.getElementById('vmAddDynMemSwitch')?.addEventListener('click', () => {
    d.dynamicMemory = !d.dynamicMemory;
    if (d.dynamicMemory) d.nestedVirtualization = false;
    renderVmAddView();
  });
  document.getElementById('vmAddNestedSwitch')?.addEventListener('click', () => {
    d.nestedVirtualization = !d.nestedVirtualization;
    if (d.nestedVirtualization) d.dynamicMemory = false;
    renderVmAddView();
  });
  document.getElementById('vmAddSnapshotsSwitch')?.addEventListener('click', (e) => {
    d.snapshotsEnabled = !d.snapshotsEnabled;
    (/** @type {Element} */ (e.currentTarget)).classList.toggle('on', d.snapshotsEnabled);
  });
  document.getElementById('vmAddDiffSwitch')?.addEventListener('click', () => {
    d.createDiffDisk = !d.createDiffDisk;
    renderVmAddView();
  });
  document.getElementById('vmAddEmptyDiskSelect')?.addEventListener('change', (e) => {
    d.diskMode = (/** @type {HTMLInputElement} */ (e.target)).value;
    renderVmAddView();
  });
  root.querySelectorAll('[data-vm-disk-type]').forEach((btn) => {
    btn.addEventListener('click', () => {
      d.diskType = btn.getAttribute('data-vm-disk-type') || 'Dynamic';
      root.querySelectorAll('[data-vm-disk-type]').forEach((b) => {
        b.classList.toggle('active', b.getAttribute('data-vm-disk-type') === d.diskType);
      });
    });
  });
  document.getElementById('vmAddSwitchSelect')?.addEventListener('change', (e) => {
    const val = (/** @type {HTMLInputElement} */ (e.target)).value;
    if (appCtx.serverAdapter.isLive) {
      d.switchId = val;
      const matched = liveSwitchList.find((s) => s.id === val);
      d.switchName = matched ? matched.name : '';
    } else {
      d.switchName = val;
    }
  });
  document.getElementById('vmAddVersionSelect')?.addEventListener('change', (e) => {
    d.version = (/** @type {HTMLInputElement} */ (e.target)).value;
  });
  document.getElementById('vmAddSbTemplateSelect')?.addEventListener('change', (e) => {
    d.secureBootTemplate = (/** @type {HTMLInputElement} */ (e.target)).value;
  });
  document.getElementById('vmAddIsolationSelect')?.addEventListener('change', (e) => {
    d.isolation = (/** @type {HTMLInputElement} */ (e.target)).value;
    normalizeVmAddConstraints();
    renderVmAddView();
  });
  document.getElementById('vmAddIgvmPath')?.addEventListener('input', (e) => {
    d.igvmPath = (/** @type {HTMLInputElement} */ (e.target)).value;
  });
  document.getElementById('vmAddPickIgvm')?.addEventListener('click', async () => {
    if (appCtx.serverAdapter.isLive) {
      const picked = await openHostFsPicker({
        client: appCtx.serverAdapter.client,
        title: t('选择 OpenHCL IGVM 固件文件'),
        mode: 'file',
        ext: '.igvm,.bin,.img',
        initialPath: d.igvmPath || 'C:\\Windows\\System32'
      });
      if (!picked) return;
      d.igvmPath = picked;
      renderVmAddView();
      return;
    }
    d.igvmPath = 'C:\\Windows\\System32\\openhcl.igvm';
    renderVmAddView();
  });
  root.querySelectorAll('[data-vm-gen]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const nextGen = Number(btn.getAttribute('data-vm-gen')) || 2;
      if (appCtx.state.vmAddHostArch === 'arm64' && nextGen === 1) return;
      d.generation = nextGen;
      normalizeVmAddConstraints();
      if (d.sourceKind === 'iso' && d.isoPath) {
        if (appCtx.serverAdapter.isLive) {
          appCtx.triggerLiveInstallMediaProbe(d.isoPath, d.generation);
        } else if (appCtx.state.vmAddLiveProbe && appCtx.state.vmAddLiveProbe.isoPath === d.isoPath) {
          appCtx.state.vmAddLiveProbe.generation = d.generation;
        }
      }
      renderVmAddView();
    });
  });
  document.getElementById('vmAddSbSwitch')?.addEventListener('click', () => {
    if (!isGen2 || isSbLockedByIsolation) return;
    d.secureBoot = !d.secureBoot;
    renderVmAddView();
  });
  document.getElementById('vmAddTpmSwitch')?.addEventListener('click', () => {
    if (!isGen2 || isTpmLockedByIsolation) return;
    d.tpm = !d.tpm;
    renderVmAddView();
  });
  const fileInput = /** @type {HTMLInputElement | null} */ (document.getElementById('vmAddFileInput'));
  fileInput?.addEventListener('change', async () => {
    const file = fileInput.files?.[0];
    if (!file) return;
    await parseSourceFile(file);
    renderVmAddView();
  });
  root.querySelectorAll('[data-vm-dropzone]').forEach((dropzone) => {
    dropzone.addEventListener('click', async (e) => {
      if (e.target === fileInput) return;
      if (appCtx.serverAdapter.isLive) {
        const picked = await openHostFsPicker({
          client: appCtx.serverAdapter.client,
          title: t('选择安装媒介（.iso / .vhd / .vhdx）'),
          mode: 'file',
          ext: '.iso,.vhd,.vhdx',
          initialPath: d.path || appCtx.resolveAppDefaultVmPath()
        });
        if (!picked) return;
        await parseSourceFile(picked);
        renderVmAddView();
        return;
      }
      fileInput?.click();
    });
    dropzone.addEventListener('dragover', (e) => {
      e.preventDefault();
      dropzone.classList.add('dragover');
    });
    dropzone.addEventListener('dragleave', () => dropzone.classList.remove('dragover'));
    dropzone.addEventListener('drop', async (e) => {
      e.preventDefault();
      dropzone.classList.remove('dragover');
      const files = e.dataTransfer?.files;
      if (!files || files.length === 0) return;
      if (files.length > 1) {
        appCtx.state.vmAddError = t('请选择单个 .iso、.vhd 或 .vhdx 文件');
        renderVmAddView();
        return;
      }
      await parseSourceFile(files[0]);
      renderVmAddView();
    });
  });

  document.getElementById('vmAddName')?.addEventListener('input', (e) => { d.name = (/** @type {HTMLInputElement} */ (e.target)).value; });

  const vmAddOsFlyout = document.getElementById('vmAddOsFlyout');
  const vmAddOsSearch = /** @type {HTMLInputElement | null} */ (document.getElementById('vmAddOsSearch'));
  const vmAddOsGrid = document.getElementById('vmAddOsGrid');
  const renderVmAddOsGrid = (query = '') => {
    if (!vmAddOsGrid) return;
    const cur = (d.osType || 'Windows').toLowerCase();
    const q = query.trim().toLowerCase();
    const list = q ? OS_TYPES.filter((n) => n.toLowerCase().includes(q)) : OS_TYPES;
    if (list.length === 0) {
      vmAddOsGrid.innerHTML = `<div class="os-picker-empty">${t('未找到匹配的系统')}</div>`;
      return;
    }
    vmAddOsGrid.innerHTML = list.map((name) => {
      const selected = name.toLowerCase() === cur ? ' selected' : '';
      const safeName = appCtx.escapeHtmlText(name);
      return `<button type="button" class="os-picker-item${selected}" data-vmadd-pick-os="${safeName}" title="${safeName}">
        <img class="os-picker-item-img" src="/ui-design/os/${encodeURIComponent(name)}.svg" alt="" />
        <span class="os-picker-item-label">${safeName}</span>
      </button>`;
    }).join('');
    vmAddOsGrid.querySelectorAll('[data-vmadd-pick-os]').forEach((btn) => {
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const picked = btn.getAttribute('data-vmadd-pick-os');
        if (!picked) return;
        d.osType = picked;
        d.secureBootTemplate = appCtx.getRecommendedSecureBootTemplate(picked);
        const img = /** @type {HTMLImageElement | null} */ (document.getElementById('vmAddOsImg'));
        const lbl = document.getElementById('vmAddOsLabel');
        const tplSelect = /** @type {HTMLInputElement | null} */ (document.getElementById('vmAddSbTemplateSelect'));
        if (img) img.src = `/ui-design/os/${picked}.svg`;
        if (lbl) lbl.textContent = picked;
        if (tplSelect) tplSelect.value = d.secureBootTemplate;
        if (vmAddOsFlyout) vmAddOsFlyout.hidden = true;
      });
    });
  };
  const positionVmAddOsFlyout = () => {
    const iconBtn = document.getElementById('vmAddIconBtn');
    if (!vmAddOsFlyout || !iconBtn || vmAddOsFlyout.hidden) return;
    const btnRect = iconBtn.getBoundingClientRect();
    const cardRect = iconBtn.closest('.vm-add-name-card')?.getBoundingClientRect() || btnRect;
    const flyoutW = Math.min(440, Math.max(260, window.innerWidth - 24));
    const left = Math.max(12, Math.min(cardRect.left, window.innerWidth - flyoutW - 12));
    const availBelow = Math.floor(window.innerHeight - btnRect.bottom - 18);
    const availAbove = Math.floor(btnRect.top - 18);
    const openUp = availBelow < 220 && availAbove > availBelow;
    const availH = openUp ? availAbove : availBelow;
    const gridMaxH = Math.max(140, Math.min(336, availH - 76));
    vmAddOsFlyout.style.width = `${flyoutW}px`;
    vmAddOsFlyout.style.left = `${Math.round(left)}px`;
    vmAddOsFlyout.style.right = 'auto';
    if (vmAddOsGrid) vmAddOsGrid.style.maxHeight = `${gridMaxH}px`;
    if (openUp) {
      vmAddOsFlyout.style.top = 'auto';
      vmAddOsFlyout.style.bottom = `${Math.round(window.innerHeight - btnRect.top + 6)}px`;
    } else {
      vmAddOsFlyout.style.bottom = 'auto';
      vmAddOsFlyout.style.top = `${Math.round(btnRect.bottom + 6)}px`;
    }
  };
  const toggleVmAddOsPicker = (e) => {
    e.stopPropagation();
    if (!vmAddOsFlyout) return;
    const willOpen = vmAddOsFlyout.hidden;
    vmAddOsFlyout.hidden = !willOpen;
    if (willOpen) {
      if (vmAddOsSearch) vmAddOsSearch.value = '';
      renderVmAddOsGrid('');
      positionVmAddOsFlyout();
      vmAddOsSearch?.focus();
    }
  };
  document.getElementById('vmAddIconBtn')?.addEventListener('click', toggleVmAddOsPicker);
  vmAddOsFlyout?.addEventListener('click', (e) => e.stopPropagation());
  vmAddOsSearch?.addEventListener('input', () => renderVmAddOsGrid(vmAddOsSearch.value));
  vmAddOsSearch?.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && vmAddOsFlyout) vmAddOsFlyout.hidden = true;
  });
  if (vmAddOsFlyout) {
    root.querySelector('.vm-add-scroll')?.addEventListener('scroll', () => {
      if (!vmAddOsFlyout.hidden) positionVmAddOsFlyout();
    }, { passive: true });
  }
  if (root.dataset.vmAddOutsideBound !== '1') {
    root.dataset.vmAddOutsideBound = '1';
    document.addEventListener('click', (e) => {
      const flyout = document.getElementById('vmAddOsFlyout');
      if (flyout && !flyout.hidden && !(/** @type {Element} */ (e.target))?.closest?.('#vmAddOsFlyout, #vmAddIconBtn')) {
        flyout.hidden = true;
      }
    });
  }
  document.getElementById('vmAddPath')?.addEventListener('input', (e) => {
    d.path = (/** @type {HTMLInputElement} */ (e.target)).value;
    d.manualPathEdited = true;
  });
  document.getElementById('vmAddPickPath')?.addEventListener('click', async () => {
    if (appCtx.serverAdapter.isLive) {
      const picked = await openHostFsPicker({
        client: appCtx.serverAdapter.client,
        title: t('选择虚拟机存放位置'),
        mode: 'dir',
        initialPath: d.path || appCtx.resolveAppDefaultVmPath()
      });
      if (!picked) return;
      d.path = picked;
      d.manualPathEdited = true;
      renderVmAddView();
      return;
    }
    const idx = appCtx.UNIFIED_VM_PATH_FALLBACKS.indexOf(d.path);
    d.path = appCtx.UNIFIED_VM_PATH_FALLBACKS[(idx + 1) % appCtx.UNIFIED_VM_PATH_FALLBACKS.length];
    d.manualPathEdited = true;
    renderVmAddView();
  });

  document.getElementById('vmAddSubmit')?.addEventListener('click', () => {
    if (root.querySelector('[data-vm-energy-input][aria-invalid="true"]')) return;
    if (appCtx.serverAdapter.isLive && appCtx.state.vmAddLiveOptionsPending) return;
    appCtx.startVmAddCreationRun(appCtx.state.vmAddCreate.simOutcome || 'success', { loop: false });
  });

  document.getElementById('vmAddCreateRetryBtn')?.addEventListener('click', () => {
    if (appCtx.state.vmAddCreate?.partialCreation) return;
    appCtx.state.vmAddError = '';
    appCtx.startVmAddCreationRun(appCtx.state.vmAddCreate.simOutcome || 'success', { loop: false });
  });
  const closeWizardToVm = ({ keepInstalling = false } = {}) => {
    if (!appCtx.serverAdapter.isLive && appCtx.state.vmAddCreate.status === 'success' && !appCtx.state.vmAddCreate.createdVmId && appCtx.state.vmAddCreate.pendingSnap) {
      const committedId = appCtx.commitCreatedDemoVm(appCtx.state.vmAddCreate.pendingSnap);
      appCtx.state.vmAddCreate.createdVmId = committedId;
      appCtx.state.vmAddCreate.pendingSnap = null;
      appCtx.state.selectedVmId = committedId;
    }
    const targetId = appCtx.state.vmAddCreate.createdVmId || appCtx.state.selectedVmId;
    const vm = appCtx.activeVms.find((item) => item.id === targetId) || appCtx.activeVms[0];
    appCtx.clearVmAddCreationTimers();
    if (!keepInstalling) {
      appCtx.clearVmAddInstallTimers();
      if (appCtx.serverAdapter.isLive && targetId && appCtx.state.vmAddStep === 4) {
        if (appCtx.state.vmAddInstall.phase === 'installing') {
          void appCtx.serverAdapter.exitUnattendedInstall(targetId).catch(() => {});
        } else if (appCtx.state.vmAddInstall.phase === 'error') {
          const dismissFn = appCtx.serverAdapter.dismissFailedUnattendedInstall || appCtx.serverAdapter.exitUnattendedInstall;
          if (typeof dismissFn === 'function') {
            void dismissFn.call(appCtx.serverAdapter, targetId).catch(() => {});
          }
        }
      }
      appCtx.releaseLiveCreationReceipt();
      appCtx.state.vmAddInstall.phase = 'config';
      appCtx.state.vmAddInstall.loopPreview = false;
      appCtx.state.vmAddInstall.progress = 0;
      appCtx.state.vmAddInstall.stageText = '';
      appCtx.state.vmAddInstall.errorMessage = '';
    }
    if (vm) {
      appCtx.state.selectedVmId = vm.id;
      if (appCtx.serverAdapter.isLive) void appCtx.safeLoadVmDetails(vm.id);
      else appCtx.activateDemoVm(vm.id);
    }
    appCtx.state.activeTabKey = 'overview';
    appCtx.state.vmAddOpen = false;
    appCtx.state.vmAddStep = 1;
    appCtx.state.vmAddLiveProbe = null;
    appCtx.state.vmAddCreate.loopPreview = false;
    appCtx.state.vmAddCreate.status = 'idle';
    appCtx.state.vmAddCreate.partialCreation = false;
    appCtx.state.vmAddCreate.configurationIssues = [];
    appCtx.state.vmAddCreate.pendingSnap = null;
    syncVmAddVisibility();
    appCtx.renderVmList();
    appCtx.renderDashboardSummary();
    appCtx.renderActiveWorkspace();
  };

  document.getElementById('vmAddCreateDoneBtn')?.addEventListener('click', () => {
    closeWizardToVm({ keepInstalling: false });
  });
  document.getElementById('vmAddCreateNextStep4Btn')?.addEventListener('click', () => {
    if (!appCtx.canUnattendInstall(d)) return;
    appCtx.clearVmAddCreationTimers();
    if (!appCtx.serverAdapter.isLive && appCtx.state.vmAddCreate.status === 'success' && !appCtx.state.vmAddCreate.createdVmId && appCtx.state.vmAddCreate.pendingSnap) {
      const committedId = appCtx.commitCreatedDemoVm(appCtx.state.vmAddCreate.pendingSnap);
      appCtx.state.vmAddCreate.createdVmId = committedId;
      appCtx.state.vmAddCreate.pendingSnap = null;
      appCtx.state.selectedVmId = committedId;
      appCtx.renderVmList();
      appCtx.renderDashboardSummary();
    }
    if (appCtx.serverAdapter.isLive && d.isoPath) {
      appCtx.triggerLiveInstallMediaProbe(d.isoPath, d.generation);
    }
    appCtx.ensureVmAddInstallDefaults();
    appCtx.state.vmAddInstall.phase = 'config';
    appCtx.state.vmAddInstall.loopPreview = false;
    appCtx.state.vmAddInstall.progress = 0;
    appCtx.state.vmAddInstall.stageText = '';
    appCtx.state.vmAddInstall.errorMessage = '';
    appCtx.state.vmAddStep = 4;
    renderVmAddView();
  });

  const syncVmAddUnattendValidationUi = () => {
    const msg = appCtx.validateVmAddUnattend(appCtx.state.vmAddInstall, appCtx.state.vmAddCreate.actualName || d.name || 'NewVM', unattendOpts?.selectedMeta || null);
    const banner = document.getElementById('vmAddUnattendErrorBanner');
    const errText = document.getElementById('vmAddUnattendErrorText');
    const startBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('vmAddUnattendStartBtn'));
    if (banner) {
      banner.hidden = !msg;
      if (msg) {
        banner.classList.add('is-warning');
        banner.classList.remove('is-error');
        /** @type {HTMLElement | null} */
        const badge = banner.querySelector('.winui-floating-banner-badge');
        if (badge) {
          badge.classList.add('is-warning');
          badge.style.width = '18px';
          badge.style.height = '18px';
          badge.style.borderRadius = '9px';
        }
        /** @type {HTMLElement | null} */
        const icon = banner.querySelector('.winui-floating-banner-badge .fi');
        if (icon) {
          icon.innerHTML = '&#xF13C;';
          icon.style.fontSize = '18px';
        }
      }
    }
    if (errText) errText.textContent = msg;
    if (startBtn) startBtn.disabled = Boolean(msg);
    return msg;
  };

  document.getElementById('vmAddUnattendEdition')?.addEventListener('change', (e) => {
    appCtx.state.vmAddInstall.edition = (/** @type {HTMLInputElement} */ (e.target)).value;
    renderVmAddView();
  });
  document.getElementById('vmAddUnattendLang')?.addEventListener('change', (e) => {
    appCtx.state.vmAddInstall.language = (/** @type {HTMLInputElement} */ (e.target)).value;
  });
  document.getElementById('vmAddUnattendUser')?.addEventListener('input', (e) => {
    appCtx.state.vmAddInstall.username = (/** @type {HTMLInputElement} */ (e.target)).value;
    syncVmAddUnattendValidationUi();
  });
  document.getElementById('vmAddUnattendPass')?.addEventListener('input', (e) => {
    appCtx.state.vmAddInstall.password = (/** @type {HTMLInputElement} */ (e.target)).value;
    syncVmAddUnattendValidationUi();
  });
  document.getElementById('vmAddUnattendPassToggle')?.addEventListener('click', () => {
    const nextShow = !appCtx.state.vmAddInstall.showPassword;
    appCtx.state.vmAddInstall.showPassword = nextShow;
    const passEl = /** @type {HTMLInputElement | null} */ (document.getElementById('vmAddUnattendPass'));
    const toggleBtn = document.getElementById('vmAddUnattendPassToggle');
    if (passEl) {
      passEl.type = nextShow ? 'text' : 'password';
      passEl.focus();
    }
    if (toggleBtn) {
      toggleBtn.title = nextShow ? t('隐藏密码') : t('显示密码');
      const iconSpan = toggleBtn.querySelector('.fi');
      if (iconSpan) iconSpan.innerHTML = nextShow ? '&#xED1A;' : '&#xE7B3;';
    }
  });
  document.getElementById('vmAddUnattendBypass')?.addEventListener('click', () => {
    appCtx.state.vmAddInstall.bypassChecks = !appCtx.state.vmAddInstall.bypassChecks;
    renderVmAddView();
  });
  document.getElementById('vmAddUnattendAutoLogon')?.addEventListener('click', () => {
    appCtx.state.vmAddInstall.autoLogon = !appCtx.state.vmAddInstall.autoLogon;
    renderVmAddView();
  });
  document.getElementById('vmAddUnattendSkipBtn')?.addEventListener('click', () => {
    closeWizardToVm({ keepInstalling: false });
  });
  document.getElementById('vmAddUnattendStartBtn')?.addEventListener('click', () => {
    if (syncVmAddUnattendValidationUi()) return;
    appCtx.startVmAddInstallRun({ loop: false });
  });
  document.getElementById('vmAddInstallBgBtn')?.addEventListener('click', () => {
    closeWizardToVm({ keepInstalling: true });
  });
  document.getElementById('vmAddInstallDoneBtn')?.addEventListener('click', () => {
    closeWizardToVm({ keepInstalling: false });
  });
  document.getElementById('vmAddInstallBackCfgBtn')?.addEventListener('click', () => {
    appCtx.cancelVmAddInstall();
    renderVmAddView();
  });
  document.getElementById('vmAddInstallBackToCfgChip')?.addEventListener('click', () => {
    appCtx.cancelVmAddInstall();
    renderVmAddView();
  });
  document.getElementById('vmAddInstallRetryBtn')?.addEventListener('click', () => {
    appCtx.startVmAddInstallRun({ loop: false });
  });
  document.getElementById('vmAddInstallLiveToggleBtn')?.addEventListener('click', () => {
    appCtx.state.vmAddInstall.livePreview = !appCtx.state.vmAddInstall.livePreview;
    try { localStorage.setItem('exhyperv.wow.installLivePreview', appCtx.state.vmAddInstall.livePreview ? '1' : '0'); } catch {}
    const btn = document.getElementById('vmAddInstallLiveToggleBtn');
    if (btn) {
      btn.title = appCtx.state.vmAddInstall.livePreview ? t('切换为简约图标') : t('展开实时画面');
      btn.innerHTML = `<span class="fi">${appCtx.state.vmAddInstall.livePreview ? '&#xED1A;' : '&#xE7B3;'}</span><span>${appCtx.state.vmAddInstall.livePreview ? t('简约图标') : t('实时画面')}</span>`;
    }
    appCtx.syncVmAddStep4LiveDom();
  });
  document.getElementById('vmAddInstallMonitorPreview')?.addEventListener('click', () => {
    const insNow = appCtx.state.vmAddInstall;
    if (insNow.phase !== 'installing') return;
    if (appCtx.isVmAddInstallLiveExpanded(insNow)) {
      document.getElementById('vmAddInstallConsoleBtn')?.click();
    } else {
      insNow.livePreview = true;
      try { localStorage.setItem('exhyperv.wow.installLivePreview', '1'); } catch {}
      const btn = document.getElementById('vmAddInstallLiveToggleBtn');
      if (btn) {
        btn.title = t('切换为简约图标');
        btn.innerHTML = `<span class="fi">&#xED1A;</span><span>${t('简约图标')}</span>`;
      }
      appCtx.syncVmAddStep4LiveDom();
    }
  });
  document.getElementById('vmAddInstallConsoleBtn')?.addEventListener('click', () => {
    const targetId = appCtx.state.vmAddCreate.createdVmId || appCtx.state.selectedVmId;
    const vm = appCtx.activeVms.find((item) => item.id === targetId) || appCtx.activeVms[0];
    if (appCtx.serverAdapter.isLive) {
      if (vm) {
        appCtx.state.selectedVmId = vm.id;
        appCtx.renderVmList();
        appCtx.renderDashboardSummary();
      }
      void appCtx.openVmConsole(appCtx.preferredConsoleMode());
      return;
    }
    if (vm) {
      vm.running = true;
      appCtx.state.selectedVmId = vm.id;
      appCtx.activateDemoVm(vm.id);
      appCtx.renderVmList();
      appCtx.renderDashboardSummary();
    }
    document.getElementById('vmConnectBtn')?.click();
  });
}
