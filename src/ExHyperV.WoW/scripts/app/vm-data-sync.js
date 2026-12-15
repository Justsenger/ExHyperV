/* VM demo hydration and live server state synchronization. */
import {
  CHECKPOINT_NODES,
  INITIAL_SERIAL_PORTS,
  INITIAL_STORAGE_ITEMS,
  MEMORY_SECTIONS,
  PROCESSOR_SECTIONS,
  VM_ITEMS,
  createDemoVmsForFixture,
  createNicAdapterState,
  formatVmSummaryConfigText,
  getDemoVmDetailFromFixture,
  networkItemsToVmAdapters,
  storageItemsToVmDisks
} from '../ui-design-data.js';
import { t, tf, tk } from '../i18n.js';
import { createServerAdapter } from '../server-adapter.js';
import { renderRemotePage } from '../remote-page.js';
import { openHostFsPicker } from '../host-fs-picker.js';
import { normalizeVmState } from '../vm-state.js';

export function createVmDataSync(appCtx) {
  const prevVmStateById = new Map();
  const pendingStateRefreshVmIds = new Set();

  function isUserInteractingInSettingsHost() {
    if (typeof document === 'undefined' || typeof document.getElementById !== 'function') return false;
    const container = document.getElementById('vmSettingsArea') || document.getElementById('vmSettingsHost');
    if (!container) return false;
    const active = document.activeElement;
    if (active && typeof container.contains === 'function' && container.contains(active)) {
      const tag = String(active.tagName || '').toUpperCase();
      const editableAttr = typeof active.getAttribute === 'function' ? active.getAttribute('contenteditable') : null;
      if (
        tag === 'INPUT' ||
        tag === 'TEXTAREA' ||
        tag === 'SELECT' ||
        (/** @type {HTMLElement} */ (active)).isContentEditable === true ||
        editableAttr === '' ||
        editableAttr === 'true'
      ) {
        return true;
      }
    }
    if (typeof container.querySelector === 'function') {
      const openOverlay = container.querySelector(
        '.winui-combo.is-open, .winui-combo-flyout:not([hidden]), [role="listbox"]:not([hidden]), [role="menu"]:not([hidden]), [aria-expanded="true"], .is-dragging'
      );
      if (openOverlay) return true;
    }
    if (typeof document.querySelector === 'function') {
      const activeOverlay = document.querySelector(
        '.winui-dialog-backdrop:not([hidden]), .host-fs-picker-backdrop:not([hidden]), .vm-delete-dialog-backdrop:not([hidden])'
      );
      if (activeOverlay) return true;
    }
    return false;
  }

  function hasDirtyVmFormEdits(vmId) {
    if (PROCESSOR_SECTIONS.some((sec) => (sec.fields || []).some((f) => f.savedValue !== undefined && f.value !== f.savedValue))) {
      return true;
    }
    if (MEMORY_SECTIONS.some((sec) => (sec.fields || []).some((f) => f.savedValue !== undefined && f.value !== f.savedValue))) {
      return true;
    }
    if (vmId) {
      const comp = appCtx.state?.computeByVm?.[vmId];
      if (comp?.draft && comp?.saved && (
        comp.draft.Count !== comp.saved.Count ||
        comp.draft.Reservation !== comp.saved.Reservation ||
        comp.draft.Limit !== comp.saved.Limit ||
        comp.draft.RelativeWeight !== comp.saved.RelativeWeight
      )) {
        return true;
      }
      const isa = appCtx.state?.isaByVm?.[vmId];
      if (isa?.draft && isa?.saved && (
        isa.draft.nested !== isa.saved.nested ||
        isa.draft.legacyOs !== isa.saved.legacyOs ||
        isa.draft.migrationEnabled !== isa.saved.migrationEnabled ||
        isa.draft.migrationMode !== isa.saved.migrationMode ||
        isa.draft.cpuBrand !== isa.saved.cpuBrand
      )) {
        return true;
      }
    }
    if (appCtx.state?.savedAffinityMask && appCtx.state?.affinityMask) {
      if (appCtx.state.affinityMask.size !== appCtx.state.savedAffinityMask.size) return true;
      for (const x of appCtx.state.affinityMask) {
        if (!appCtx.state.savedAffinityMask.has(x)) return true;
      }
    }
    return false;
  }

  function renderWorkspacePreservingScroll() {
    if (typeof document === 'undefined' || typeof document.querySelectorAll !== 'function') {
      appCtx.renderActiveWorkspace();
      return;
    }
    const selectors = ['.vm-overview-scroll', '.settings-host-scroll', '.vm-overview-rail', '#vmSettingsHost'];
    const saved = selectors.map((sel) => {
      const el = document.querySelector(sel);
      return el ? { sel, top: el.scrollTop, left: el.scrollLeft } : null;
    }).filter(Boolean);
    appCtx.renderActiveWorkspace();
    saved.forEach((item) => {
      const el = document.querySelector(item.sel);
      if (el) {
        el.scrollTop = item.top;
        el.scrollLeft = item.left;
      }
    });
  }
  function getActiveFixturePresetId() {
    return String(appCtx.state?.fixturePresetId || appCtx.fixtureTransport?.presetId || 'default').trim() || 'default';
  }

  function getRawDemoFixtureConditions(vm) {
    if (!vm?.id) return null;
    if (vm.fixtureConditions && typeof vm.fixtureConditions === 'object') {
      return structuredClone(vm.fixtureConditions);
    }
    const presetId = getActiveFixturePresetId();
    const detail = appCtx.fixtureTransport?.getVmDetail
      ? appCtx.fixtureTransport.getVmDetail(vm.id, { baseTemplate: vm })
      : getDemoVmDetailFromFixture(vm.id, presetId);
    return detail?.conditions && typeof detail.conditions === 'object'
      ? structuredClone(detail.conditions)
      : null;
  }

  function syncDemoVmDetailConditions(vm) {
    if (!vm?.id || appCtx.serverAdapter?.isLive) return null;
    if (!appCtx.state.demoVmDetailsByVm) appCtx.state.demoVmDetailsByVm = {};
    const detail =
      appCtx.state.demoVmDetailsByVm[vm.id] ||
      appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ||
      null;
    if (!detail) return null;

    const curState = normalizeVmState(vm.state ?? vm.stateRaw);
    const baseCond = detail._fixtureConditions !== undefined
      ? detail._fixtureConditions
      : (detail.conditions ? structuredClone(detail.conditions) : getRawDemoFixtureConditions(vm));
    detail._fixtureConditions = baseCond || null;

    if (baseCond && normalizeVmState(baseCond.state) === curState) {
      detail.conditions = baseCond;
      const rev = String(baseCond.vmRevision ?? '').trim();
      if (rev) {
        detail.vmRevision = rev;
        vm.vmRevision = rev;
      }
    } else if (baseCond || detail.conditions) {
      if (!detail.conditions || normalizeVmState(detail.conditions.state) !== curState) {
        detail.conditions = null;
      }
    }

    appCtx.state.demoVmDetailsByVm[vm.id] = detail;
    if (!appCtx.serverAdapter?.isLive && appCtx.serverAdapter?.state?.vmDetailsByVm) {
      appCtx.serverAdapter.state.vmDetailsByVm[vm.id] = detail;
    }
    return detail;
  }

  function ensureDemoVmDetail(vm) {
    if (!vm?.id || appCtx.serverAdapter?.isLive) return null;
    if (!appCtx.state.demoVmDetailsByVm) appCtx.state.demoVmDetailsByVm = {};
    if (!appCtx.state.demoVmDetailsByVm[vm.id]) {
      const presetId = getActiveFixturePresetId();
      let detail = appCtx.fixtureTransport?.getVmDetail
        ? appCtx.fixtureTransport.getVmDetail(vm.id, { baseTemplate: vm })
        : getDemoVmDetailFromFixture(vm.id, presetId);
      if (!detail && vm.fixtureConditions && typeof vm.fixtureConditions === 'object') {
        detail = {
          vmId: vm.id,
          guid: vm.guid || vm.id,
          name: vm.name || vm.id,
          state: normalizeVmState(vm.state ?? vm.stateRaw),
          isFixture: true,
          fixturePresetId: presetId,
          conditions: structuredClone(vm.fixtureConditions),
          vmRevision: String(vm.vmRevision || vm.fixtureConditions.vmRevision || '').trim()
        };
      }
      if (detail) {
        detail._fixtureConditions = detail.conditions ? structuredClone(detail.conditions) : null;
        appCtx.state.demoVmDetailsByVm[vm.id] = detail;
      }
    }
    return syncDemoVmDetailConditions(vm);
  }

  function getVmDetail(vmId) {
    if (!vmId) return null;
    if (appCtx.serverAdapter?.isLive) {
      return appCtx.serverAdapter.state?.vmDetailsByVm?.[vmId] ?? null;
    }
    const vm = (appCtx.activeVms || []).find((v) => v.id === vmId);
    if (!vm) {
      return appCtx.state?.demoVmDetailsByVm?.[vmId] ?? null;
    }
    return ensureDemoVmDetail(vm);
  }

  function buildAdvSettingsFromDetail(detail) {
    const res = detail.displayResolution;
    const rawResType = res?.ResolutionType ?? res?.resolutionType;
    const resType = rawResType == null ? null : Number(rawResType);
    const resW = res?.Width ?? res?.width;
    const resH = res?.Height ?? res?.height;
    let resolutionText = t('默认');
    let resolutionKnown = Boolean(res);
    if (!res) {
      resolutionKnown = false;
    } else if (resType === 3 && resW && resH) {
      resolutionText = `${resW} x ${resH}`;
    } else if (resType === 2 && resW && resH) {
      resolutionText = tf('最大分辨率（{0} x {1}）', resW, resH);
    } else if (resType === 4 || resType === 0) {
      resolutionText = t('默认');
    } else if (resType === null) {
      resolutionKnown = false;
    } else if (Number.isFinite(resType)) {
      resolutionText = resW && resH
        ? tf('当前策略 {0}（{1} x {2}）', resType, resW, resH)
        : tf('当前策略 {0}', resType);
      resolutionKnown = false;
    }
    if (res && res.isKnownResolution === false) {
      resolutionKnown = false;
    }

    const toNullableBool = (v) => (v === null || v === undefined ? null : Boolean(v));
    const sec = detail.sec || {};
    const vtpm = detail.vtpm || {};
    const consoleFeatures = detail.consoleFeatures || {};
    const rawBindHostTpm = vtpm.BindToHostTpm ?? vtpm.bindToHostTpm;
    const rawVbsOptOut = vtpm.VirtualizationBasedSecurityOptOut ?? vtpm.virtualizationBasedSecurityOptOut;
    const rawMigDis = vtpm.MigrationDisabled ?? vtpm.migrationDisabled;
    const rawMigPol = vtpm.MigratablePolicy ?? vtpm.migratablePolicy;
    const rawSbTplId = String(sec.SecureBootTemplateId ?? sec.secureBootTemplateId ?? '').trim();
    return {
      secureBoot: Boolean(sec.SecureBootEnabled ?? sec.secureBootEnabled),
      secureBootTemplate: resolveSecureBootTemplateLabel(
        rawSbTplId,
        detail.secureBootTemplates || appCtx.serverAdapter?.state?.secureBootTemplates
      ),
      secureBootTemplateId: rawSbTplId,
      tpmEnabled: Boolean(vtpm.TpmEnabled ?? vtpm.tpmEnabled ?? sec.TpmEnabled ?? sec.tpmEnabled),
      encryptState: Boolean(vtpm.EncryptEnabled ?? vtpm.encryptEnabled ?? sec.EncryptEnabled ?? sec.encryptEnabled),
      shielding: Boolean(vtpm.Shielded ?? vtpm.shielded ?? sec.Shielded ?? sec.shielded),
      bindHostTpm: toNullableBool(rawBindHostTpm),
      vbsOptOut: toNullableBool(rawVbsOptOut),
      migratableDisabled: rawMigDis !== undefined && rawMigDis !== null
        ? Boolean(rawMigDis)
        : rawMigPol !== undefined && rawMigPol !== null
          ? Number(rawMigPol) === 1
          : null,
      fullScsi: detail.allowFullScsiCommandSet != null ? Boolean(detail.allowFullScsiCommandSet) : false,
      numLock: detail.numLock != null ? Boolean(detail.numLock) : false,
      consoleSupport:
        detail.consoleSupportEnabled != null ? Boolean(detail.consoleSupportEnabled) : false,
      consoleClipboard: (consoleFeatures.Clipboard ?? consoleFeatures.clipboard) !== false,
      consoleAudioOutput: (consoleFeatures.AudioOutput ?? consoleFeatures.audioOutput) !== false,
      consoleAudioInput: (consoleFeatures.AudioInput ?? consoleFeatures.audioInput) !== false,
      resolution: resolutionText,
      resolutionKnown,
      resolutionType: resType,
      lockOnDisconnect: detail.lockOnDisconnect != null ? Boolean(detail.lockOnDisconnect) : false,
      hibernation: detail.enableHibernation != null ? Boolean(detail.enableHibernation) : false,
      turnOffOnRestart: detail.turnOffOnGuestRestart != null ? Boolean(detail.turnOffOnGuestRestart) : false,
      batteryPassthrough: Boolean(detail.battery?.Enabled ?? detail.battery?.enabled),
      secAvailable: detail.sec != null,
      batteryAvailable: detail.battery != null && (detail.battery.Available ?? detail.battery.available) !== false,
      hibernationAvailable: detail.enableHibernation !== null && detail.enableHibernation !== undefined,
      turnOffOnRestartAvailable: detail.turnOffOnGuestRestart !== null && detail.turnOffOnGuestRestart !== undefined,
      consoleSupportAvailable: detail.consoleSupportEnabled !== null && detail.consoleSupportEnabled !== undefined,
      lockOnDisconnectAvailable: detail.lockOnDisconnect !== null && detail.lockOnDisconnect !== undefined,
      fullScsiAvailable: detail.allowFullScsiCommandSet !== null && detail.allowFullScsiCommandSet !== undefined,
      numLockAvailable: detail.numLock !== null && detail.numLock !== undefined
    };
  }

  function buildVtpmStateFromDetail(vtpmRaw) {
    if (!vtpmRaw || typeof vtpmRaw !== 'object') {
      return {
        kpConfigured: false,
        hasPreviousKey: false,
        localGuardianName: '',
        boundHost: '',
        authorizedHosts: [],
        signingThumbprint: '',
        keyReadError: '',
        guestStateDescription: '',
        guestStateFile: ''
      };
    }
    const rawHosts = vtpmRaw.AuthorizedHosts ?? vtpmRaw.authorizedHosts;
    const authHosts = Array.isArray(rawHosts)
      ? rawHosts.map((h, i) => ({
          id: (h.IsLocal ?? h.isLocal) ? 'local' : `host-${i}`,
          name: h.Name ?? h.name ?? '',
          thumbprint:
            h.SigningThumbprint ?? h.signingThumbprint ?? h.EncryptionThumbprint ?? h.encryptionThumbprint ?? '',
          isLocal: Boolean(h.IsLocal ?? h.isLocal),
          isOwner: Boolean(h.IsOwner ?? h.isOwner ?? false)
        }))
      : [];
    const guardian = vtpmRaw.LocalGuardianName ?? vtpmRaw.localGuardianName ?? '';
    return {
      kpConfigured: Boolean(vtpmRaw.KeyProtectorConfigured ?? vtpmRaw.keyProtectorConfigured),
      hasPreviousKey: Boolean(vtpmRaw.HasPreviousKey ?? vtpmRaw.hasPreviousKey),
      localGuardianName: guardian,
      boundHost: guardian ? tf('{0}（当前宿主机）', guardian) : authHosts[0]?.name || '',
      authorizedHosts: authHosts,
      signingThumbprint: vtpmRaw.LocalSigningThumbprint ?? vtpmRaw.localSigningThumbprint ?? '',
      keyReadError: String(vtpmRaw.KeyReadError ?? vtpmRaw.keyReadError ?? ''),
      guestStateDescription: String(vtpmRaw.GuestStateDescription ?? vtpmRaw.guestStateDescription ?? ''),
      guestStateFile:
        vtpmRaw.GuestStateFile ?? vtpmRaw.guestStateFile ?? vtpmRaw.GuestStateDescription ?? vtpmRaw.guestStateDescription ?? ''
    };
  }

  function getEffectiveVmCores(vm) {
    if (!vm) return 12;
    return appCtx.state.computeByVm?.[vm.id]?.saved?.Count ?? vm.cores ?? 12;
  }

  function ensureMemoryStateForVm(vm) {
    if (!vm?.id) return null;
    if (!appCtx.state.memoryByVm) appCtx.state.memoryByVm = {};
    if (!appCtx.state.memoryByVm[vm.id]) {
      const detail = !appCtx.serverAdapter?.isLive ? ensureDemoVmDetail(vm) : null;
      const mr = detail?.memRaw || null;
      const mmioSrc = detail?.mmioRaw || detail?.mmio || null;
      const map = {};
      for (const sec of MEMORY_SECTIONS) {
        const isMmioSec = sec.titleEnShort === 'MMIO';
        const srcObj = isMmioSec && mmioSrc ? mmioSrc : mr;
        for (const f of sec.fields || []) {
          const snap = appCtx.demoSnapshots.memoryFields[f.id];
          let val = snap ? snap.value : f.value;
          let savedVal = snap ? snap.savedValue : val;
          if (srcObj && typeof srcObj === 'object') {
            const camelKey = f.id.charAt(0).toLowerCase() + f.id.slice(1);
            if (f.id in srcObj || camelKey in srcObj) {
              const rawVal = f.id in srcObj ? srcObj[f.id] : srcObj[camelKey];
              val = f.kind === 'toggle' ? Boolean(rawVal) : rawVal == null ? '' : String(rawVal);
              savedVal = val;
            }
          }
          map[f.id] = { value: val, savedValue: savedVal };
        }
      }
      const startupNum = mr?.Startup ?? vm.memoryMiB ?? Math.round((Number(vm.memoryGb) || 2) * 1024);
      const startupMib = String(Math.max(32, Math.round(Number(startupNum) || 2048)));
      map.Startup = { value: startupMib, savedValue: startupMib };
      appCtx.state.memoryByVm[vm.id] = map;
    }
    return appCtx.state.memoryByVm[vm.id];
  }

  function syncMemorySectionFieldsFromVm(vm) {
    const map = ensureMemoryStateForVm(vm);
    if (!map) return;
    for (const sec of MEMORY_SECTIONS) {
      for (const f of sec.fields || []) {
        const entry = map[f.id];
        if (entry) {
          f.value = entry.value;
          f.savedValue = entry.savedValue;
        }
      }
    }
  }

  function saveMemorySectionFieldsToVm(vm) {
    if (!vm?.id) return;
    const map = ensureMemoryStateForVm(vm) || {};
    for (const sec of MEMORY_SECTIONS) {
      for (const f of sec.fields || []) {
        map[f.id] = { value: f.value, savedValue: f.savedValue ?? f.value };
      }
    }
    appCtx.state.memoryByVm[vm.id] = map;
  }

  function syncProcessorFieldsFromVm(vm) {
    if (!vm?.id) return;
    const countVal = String(getEffectiveVmCores(vm));
    const countF = appCtx.getProcessorField('Count');
    if (countF) {
      countF.value = countVal;
      countF.savedValue = countVal;
    }
    const compSaved = appCtx.state.computeByVm?.[vm.id]?.saved;
    if (compSaved) {
      for (const key of ['Reservation', 'Limit', 'RelativeWeight']) {
        const fld = appCtx.getProcessorField(key);
        if (fld && compSaved[key] !== undefined) {
          const strVal = String(compSaved[key]);
          fld.value = strVal;
          fld.savedValue = strVal;
        }
      }
    }
    const detail = !appCtx.serverAdapter?.isLive ? ensureDemoVmDetail(vm) : null;
    if (detail?.procRaw?.SmtMode) {
      const smtF = appCtx.getProcessorField('SmtMode');
      if (smtF) {
        const smtVal = String(detail.procRaw.SmtMode);
        smtF.value = smtVal;
        smtF.savedValue = smtVal;
      }
    }
    const isaSaved = appCtx.state.isaByVm?.[vm.id]?.saved;
    const nestedF = appCtx.getProcessorField('ExposeVirtualizationExtensions');
    if (nestedF && isaSaved) {
      nestedF.value = Boolean(isaSaved.nested);
      nestedF.savedValue = Boolean(isaSaved.nested);
    }
  }

  function buildDemoBootEntriesForVm(vm) {
    const isGen1 = Number(vm?.generation ?? vm?.gen ?? 2) === 1;
    const entries = [];
    if (!isGen1) {
      entries.push({ id: `boot-${vm.id}-efi`, name: t('固件文件'), description: '\\EFI\\Microsoft\\Boot\\bootmgfw.efi', glyph: '\uE74C' });
    }
    (vm?.disks || []).forEach((d, idx) => {
      if (d.driveType === 'DvdDrive') {
        entries.push({ id: `boot-${vm.id}-dvd-${idx}`, name: t('DVD 驱动器'), description: d.title || t('光驱'), glyph: '\uE958' });
      } else {
        entries.push({ id: `boot-${vm.id}-disk-${idx}`, name: t('硬盘驱动器'), description: d.title || t('虚拟磁盘.vhdx'), glyph: '\uEDA2' });
      }
    });
    (vm?.adapters || []).forEach((a, idx) => {
      entries.push({ id: `boot-${vm.id}-net-${idx}`, name: a.title || t('网络适配器'), description: a.subtitle || 'Default Switch', glyph: '\uE774' });
    });
    return entries.length > 0 ? entries : structuredClone(appCtx.demoSnapshots.bootEntries);
  }

  function ensureDemoBootEntriesForVm(vm) {
    if (!vm?.id) return structuredClone(appCtx.demoSnapshots.bootEntries);
    if (!appCtx.state.bootEntriesByVm[vm.id]) {
      appCtx.state.bootEntriesByVm[vm.id] = buildDemoBootEntriesForVm(vm);
    }
    return appCtx.state.bootEntriesByVm[vm.id];
  }

  function ensureDemoAdvSettingsForVm(vm) {
    if (!vm?.id) return structuredClone(appCtx.demoSnapshots.advSettings);
    if (!appCtx.state.advSettingsByVm[vm.id]) {
      const detail = ensureDemoVmDetail(vm);
      if (detail && (detail.power || detail.console || detail.compat || detail.sec !== undefined)) {
        appCtx.state.advSettingsByVm[vm.id] = buildAdvSettingsFromDetail(detail);
      } else {
        const cloned = structuredClone(appCtx.demoSnapshots.advSettings);
        if (Number(vm.generation ?? vm.gen ?? 2) === 1) {
          cloned.secureBoot = false;
          cloned.tpmEnabled = false;
          cloned.encryptState = false;
          cloned.shielding = false;
        }
        appCtx.state.advSettingsByVm[vm.id] = cloned;
      }
    }
    return appCtx.state.advSettingsByVm[vm.id];
  }

  function ensureDemoCheckpointsForVm(vm) {
    if (!vm?.id) return structuredClone(CHECKPOINT_NODES);
    if (!appCtx.state.checkpointNodesByVm[vm.id]) {
      const detail = ensureDemoVmDetail(vm);
      if (Array.isArray(detail?.checkpointNodes) && detail.checkpointNodes.length > 0) {
        appCtx.state.checkpointNodesByVm[vm.id] = structuredClone(detail.checkpointNodes);
      } else if (Array.isArray(vm.checkpointNodes) && vm.checkpointNodes.length > 0) {
        appCtx.state.checkpointNodesByVm[vm.id] = structuredClone(vm.checkpointNodes);
      } else if (detail?.checkpoints?.hasExplicitNodes && getActiveFixturePresetId() !== 'default') {
        appCtx.state.checkpointNodesByVm[vm.id] = [];
      } else {
        const firstDisk = (vm.disks || []).find((d) => d.driveType !== 'DvdDrive' && d.diskType !== 'Physical');
        const baseTitle = String(firstDisk?.title || vm.name || 'VM').replace(/\.(a?vhdx?|vhd)$/i, '');
        const ext = /\.vhd$/i.test(String(firstDisk?.title || '')) ? 'vhd' : 'vhdx';
        const nodes = structuredClone(CHECKPOINT_NODES).map((n) => ({
          ...n,
          diskName: String(n.diskName || 'Win11-Dev.vhdx')
            .replace(/^Win11-Dev/i, baseTitle)
            .replace(/\.vhdx$/i, `.${ext}`)
            .replace(/\.avhdx$/i, `.a${ext}`)
        }));
        appCtx.state.checkpointNodesByVm[vm.id] = nodes;
      }
    }
    return appCtx.state.checkpointNodesByVm[vm.id];
  }

  function hydrateDemoVm(vm) {
    if (!vm || !vm.id || appCtx.serverAdapter.isLive) return;
    const detail = ensureDemoVmDetail(vm);
    const isDefaultPreset = getActiveFixturePresetId() === 'default';
    if (!Array.isArray(appCtx.state.storageItemsByVm[vm.id])) {
      if (isDefaultPreset && vm.id === 'vm-test') {
        appCtx.state.storageItemsByVm[vm.id] = structuredClone(INITIAL_STORAGE_ITEMS);
      } else if (Array.isArray(vm.storageItems) && vm.storageItems.length > 0) {
        appCtx.state.storageItemsByVm[vm.id] = structuredClone(vm.storageItems);
      } else if (Array.isArray(detail?.storageItems) && detail.storageItems.length > 0) {
        appCtx.state.storageItemsByVm[vm.id] = structuredClone(detail.storageItems);
      } else {
        appCtx.state.storageItemsByVm[vm.id] = (vm.disks || []).map((d, idx) => ({
          id: d.key || `st-${vm.id}-${idx}`,
          driveType: d.driveType || 'HardDisk',
          diskType: d.diskType || 'Virtual',
          vhdType: d.vhdType || (String(d.vhdFormat || '').includes('差') ? 'Differencing' : String(d.vhdFormat || '').includes('固') ? 'Fixed' : 'Dynamic'),
          vhdFormat: d.vhdFormat || t('动态扩展'),
          displayName: d.title || t('虚拟磁盘.vhdx'),
          sizeText: d.fileSizeText || d.capacityText || '',
          capacityText: d.capacityText || '',
          parentPath: d.parentPath || '',
          basePath: d.basePath || '',
          diffDepth: d.diffDepth,
          controllerType: d.controllerType || (Number(vm.generation ?? vm.gen ?? 2) === 1 ? 'IDE' : 'SCSI'),
          controllerNumber: d.controllerNumber ?? 0,
          controllerLocation: d.controllerLocation ?? idx,
          path: d.path || '',
          hasIsoMedia: Boolean(d.hasIsoMedia),
          isPassthroughStale: Boolean(d.isPassthroughStale),
          expanded: false
        }));
      }
    }
    vm.storageItems = appCtx.state.storageItemsByVm[vm.id];
    vm.disks = storageItemsToVmDisks(appCtx.state.storageItemsByVm[vm.id], vm.disks || []);

    if (!Array.isArray(appCtx.state.networkAdaptersByVm[vm.id])) {
      const seedAdapters = Array.isArray(vm.adapters) && vm.adapters.length > 0
        ? vm.adapters
        : (Array.isArray(detail?.networkAdapters) ? detail.networkAdapters : []);
      appCtx.state.networkAdaptersByVm[vm.id] = seedAdapters.map((a, idx) => createNicAdapterState(a, idx));
    }
    vm.adapters = networkItemsToVmAdapters(appCtx.state.networkAdaptersByVm[vm.id], vm.adapters || []);

    if (!Array.isArray(appCtx.state.gpuAssignmentsByVm[vm.id])) {
      appCtx.state.gpuAssignmentsByVm[vm.id] = Array.isArray(vm.gpus) ? structuredClone(vm.gpus) : [];
    }
    if (!Array.isArray(appCtx.state.serialPortsByVm[vm.id])) {
      appCtx.state.serialPortsByVm[vm.id] = structuredClone(detail?.serialPorts || INITIAL_SERIAL_PORTS);
    }
    if (!Array.isArray(appCtx.state.pcieDevicesByVm[vm.id])) {
      appCtx.state.pcieDevicesByVm[vm.id] = structuredClone(detail?.pcieDevices || []);
    }
    if (!appCtx.state.pcieSettingsByVm[vm.id] && detail?.pcie) {
      const bootAvailRaw = detail.pcie.BootPciExpressAvailable ?? detail.pcie.bootPciExpressAvailable;
      appCtx.state.pcieSettingsByVm[vm.id] = {
        emulationEnabled: Boolean(detail.pcie.EmulationEnabled ?? detail.pcie.emulationEnabled ?? true),
        topology: String(detail.pcie.Topology ?? detail.pcie.topology ?? '0'),
        bootVpci: Boolean(detail.pcie.BootPciExpress ?? detail.pcie.bootPciExpress ?? false),
        bootVpciAvailable: bootAvailRaw !== false
      };
    }
    if (!appCtx.state.vtpmByVm[vm.id]) {
      appCtx.state.vtpmByVm[vm.id] = buildVtpmStateFromDetail(detail?.vtpm);
    }
    if (!appCtx.state.computeByVm[vm.id] && detail?.procRaw) {
      const pr = detail.procRaw;
      const computeObj = {
        Count: Number(pr.Count ?? vm.cores ?? 4),
        Reservation: Number(pr.Reservation ?? 0) / 1000,
        Limit: Math.min(100, Number(pr.Limit ?? 100000) / 1000),
        RelativeWeight: Number(pr.RelativeWeight ?? 100)
      };
      appCtx.state.computeByVm[vm.id] = { saved: { ...computeObj }, draft: { ...computeObj } };
    }
    if (!appCtx.state.isaByVm[vm.id]) {
      const pr = detail?.procRaw;
      const initIsa = {
        nested: pr && 'ExposeVirtualizationExtensions' in pr
          ? Boolean(pr.ExposeVirtualizationExtensions)
          : !detail?.isArm64Host,
        legacyOs: Boolean(pr?.CompatibilityForOlderOperatingSystemsEnabled ?? false),
        migrationEnabled: Boolean(pr?.CompatibilityForMigrationEnabled ?? false),
        migrationMode: String(pr?.CompatibilityForMigrationMode || 'MinimumFeatureSet'),
        cpuBrand: String(pr?.CpuBrandString || '')
      };
      appCtx.state.isaByVm[vm.id] = { saved: { ...initIsa }, draft: { ...initIsa } };
    }
    if (appCtx.state.checkpointEnabledByVm[vm.id] === undefined && detail) {
      appCtx.state.checkpointEnabledByVm[vm.id] = detail.checkpointsEnabled !== false;
    }
    if (detail?.vmRevision) {
      vm.vmRevision = detail.vmRevision;
    }
    ensureMemoryStateForVm(vm);
    vm.configText = formatVmSummaryConfigText(vm);
  }

  function hydrateDemoVms(vms) {
    if (appCtx.serverAdapter.isLive || !Array.isArray(vms)) return;
    vms.forEach((vm) => hydrateDemoVm(vm));
  }

  function activateDemoVm(vmId) {
    if (appCtx.serverAdapter.isLive) return;
    const vm = appCtx.activeVms.find((v) => v.id === vmId) || appCtx.activeVms[0];
    if (!vm) return;
    hydrateDemoVm(vm);
    const detail = ensureDemoVmDetail(vm);
    if (detail?.host) {
      appCtx.state.vmAddHostArch = detail.host.isArm64 ? 'arm64' : 'x64';
      if (detail.host.cpuModel) appCtx.state.hostCpuModel = detail.host.cpuModel;
      if (detail.host.logicalCores) appCtx.state.hostLogicalCores = detail.host.logicalCores;
    }
    appCtx.state.storageItems = appCtx.state.storageItemsByVm[vm.id] || [];
    appCtx.state.bootEntries = ensureDemoBootEntriesForVm(vm);
    appCtx.state.advSettings = ensureDemoAdvSettingsForVm(vm);
    appCtx.state.checkpointNodes = ensureDemoCheckpointsForVm(vm);
    appCtx.state.checkpointEnabled = appCtx.state.checkpointEnabledByVm[vm.id] ?? (detail?.checkpointsEnabled !== false);
    if (appCtx.state.checkpointNodes.length === 0) {
      appCtx.state.checkpointSelectedId = '';
    } else if (!appCtx.state.checkpointNodes.some((n) => n.id === appCtx.state.checkpointSelectedId)) {
      const curNode =
        appCtx.state.checkpointNodes.find((n) => n.isCurrent || n.type === 'Current') ||
        appCtx.state.checkpointNodes[appCtx.state.checkpointNodes.length - 1];
      appCtx.state.checkpointSelectedId = curNode?.id || '';
    }
    syncMemorySectionFieldsFromVm(vm);
    syncProcessorFieldsFromVm(vm);
  }

  const getVm = () => appCtx.activeVms.find((v) => v.id === appCtx.state.selectedVmId) || appCtx.activeVms[0] || appCtx.EMPTY_LIVE_VM;

  const KNOWN_SB_TEMPLATES = {
    '1734c6e8-3154-4dda-ba5f-a874cc483422': 'Microsoft Windows',
    '272e7447-90a4-4563-a4b9-8e4ab00526ce': tk('Microsoft UEFI 证书颁发机构'),
    '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3': tk('受防护的开源 VM')
  };

  function resolveSecureBootTemplateLabel(templateId, templates = []) {
    const clean = String(templateId || '').trim().toLowerCase().replace(/[{}]/g, '');
    if (!clean) return 'Microsoft Windows';
    if (KNOWN_SB_TEMPLATES[clean]) return KNOWN_SB_TEMPLATES[clean];
    const hit = (Array.isArray(templates) ? templates : []).find((t) =>
      String(t.Id ?? t.id ?? '').trim().toLowerCase().replace(/[{}]/g, '') === clean
    );
    const name = String(hit?.Name ?? hit?.name ?? '').toLowerCase();
    if (name.includes('uefi')) return tk('Microsoft UEFI 证书颁发机构');
    if (name.includes('shielded') || name.includes('open source') || name.includes('开源')) return tk('受防护的开源 VM');
    return 'Microsoft Windows';
  }

  function applyVmDetailToState(vmId, detailOverride = null) {
    if (!vmId) return false;
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    if (!isLive) {
      const vm = (appCtx.activeVms || []).find((v) => v.id === vmId);
      if (detailOverride && typeof detailOverride === 'object') {
        if (!appCtx.state.demoVmDetailsByVm) appCtx.state.demoVmDetailsByVm = {};
        const nextDetail = { ...detailOverride, isFixture: detailOverride.isFixture !== false };
        nextDetail._fixtureConditions = nextDetail.conditions ? structuredClone(nextDetail.conditions) : null;
        appCtx.state.demoVmDetailsByVm[vmId] = nextDetail;
        if (appCtx.serverAdapter?.state?.vmDetailsByVm) {
          appCtx.serverAdapter.state.vmDetailsByVm[vmId] = nextDetail;
        }
      }
      const detail = vm ? ensureDemoVmDetail(vm) : (appCtx.state.demoVmDetailsByVm?.[vmId] ?? null);
      if (!detail) return false;
      const syncedRev = String(detail.vmRevision ?? detail.conditions?.vmRevision ?? '').trim();
      if (syncedRev) {
        detail.vmRevision = syncedRev;
        if (vm) vm.vmRevision = syncedRev;
      }
      if (detail.power || detail.console || detail.compat || detail.sec !== undefined) {
        const vmAdv = buildAdvSettingsFromDetail(detail);
        appCtx.state.advSettingsByVm[vmId] = vmAdv;
        if (vmId === appCtx.state.selectedVmId) {
          appCtx.state.advSettings = structuredClone(vmAdv);
        }
      }
      if (detail.vtpm) {
        appCtx.state.vtpmByVm[vmId] = buildVtpmStateFromDetail(detail.vtpm);
      }
      if (detail.pcie) {
        const bootAvailRaw = detail.pcie.BootPciExpressAvailable ?? detail.pcie.bootPciExpressAvailable;
        appCtx.state.pcieSettingsByVm[vmId] = {
          emulationEnabled: Boolean(detail.pcie.EmulationEnabled ?? detail.pcie.emulationEnabled ?? true),
          topology: String(detail.pcie.Topology ?? detail.pcie.topology ?? '0'),
          bootVpci: Boolean(detail.pcie.BootPciExpress ?? detail.pcie.bootPciExpress ?? false),
          bootVpciAvailable: bootAvailRaw !== false
        };
      }
      if (Array.isArray(detail.checkpointNodes) && detail.checkpointNodes.length > 0) {
        appCtx.state.checkpointNodesByVm[vmId] = structuredClone(detail.checkpointNodes);
        appCtx.state.checkpointEnabledByVm[vmId] = detail.checkpointsEnabled !== false;
        if (vmId === appCtx.state.selectedVmId) {
          appCtx.state.checkpointNodes = structuredClone(detail.checkpointNodes);
          appCtx.state.checkpointEnabled = detail.checkpointsEnabled !== false;
        }
      }
      return true;
    }
    const detail = detailOverride || appCtx.serverAdapter.state.vmDetailsByVm?.[vmId];
    const vm = appCtx.activeVms.find((v) => v.id === vmId);
    const isSelected = vmId === appCtx.state.selectedVmId;

    if (!detail) {
      if (isSelected && appCtx.state._hydratedVmId !== vmId) {
        appCtx.state.bootEntries = [];
        appCtx.state.checkpointNodes = [];
        appCtx.state.checkpointSelectedId = '';
        appCtx.state.storageItems = structuredClone(appCtx.state.storageItemsByVm[vmId] || []);
        if (!appCtx.state.serialPortsByVm[vmId]) appCtx.state.serialPortsByVm[vmId] = [];
        if (!appCtx.state.networkAdaptersByVm[vmId]) appCtx.state.networkAdaptersByVm[vmId] = vm?.adapters ? structuredClone(vm.adapters) : [];
        appCtx.state.affinityMask = new Set();
        appCtx.state.savedAffinityMask = new Set();
        const vmFeatures = appCtx.readCachedVmConsoleFeatures(vmId);
        appCtx.state.advSettings = {
          secureBoot: false,
          secureBootTemplate: 'Microsoft Windows',
          tpmEnabled: false,
          encryptState: false,
          shielding: false,
          bindHostTpm: false,
          vbsOptOut: false,
          migratableDisabled: false,
          fullScsi: false,
          numLock: false,
          consoleSupport: false,
          ...vmFeatures,
          resolution: t('默认'),
          resolutionKnown: false,
          lockOnDisconnect: false,
          hibernation: false,
          turnOffOnRestart: false,
          batteryPassthrough: false,
          secAvailable: false,
          batteryAvailable: false,
          hibernationAvailable: false,
          turnOffOnRestartAvailable: false,
          consoleSupportAvailable: false,
          lockOnDisconnectAvailable: false,
          fullScsiAvailable: false,
          numLockAvailable: false
        };
      }
      return false;
    }

    appCtx.state.storageItemsByVm[vmId] = structuredClone(detail.storageItems || []);
    if (Array.isArray(detail.gpus)) {
      if (vm) {
        vm.gpus = detail.gpus;
        vm.gpuText = detail.gpus[0]?.title || '';
      }
      appCtx.state.gpuAssignmentsByVm[vmId] = detail.gpus;
    }
    if (vm) {
      if (detail.configurationFilePath) vm.configPath = detail.configurationFilePath;
      vm.disks = detail.disks || vm.disks;
      vm.storageItems = detail.storageItems || vm.storageItems;
      if (Array.isArray(detail.networkAdapters)) vm.adapters = detail.networkAdapters;
    }
    appCtx.state.bootEntriesByVm[vmId] = structuredClone(detail.bootEntries || []);
    appCtx.state.checkpointNodesByVm[vmId] = structuredClone(detail.checkpointNodes || []);
    appCtx.state.checkpointEnabledByVm[vmId] = detail.checkpointsEnabled !== false;
    appCtx.state.serialPortsByVm[vmId] = structuredClone(detail.serialPorts || []);
    if (vm) syncVmNetworkAdaptersState(vmId, vm.adapters);

    if (detail.vtpm) {
      const rawHosts = detail.vtpm.AuthorizedHosts ?? detail.vtpm.authorizedHosts;
      const authHosts = Array.isArray(rawHosts)
        ? rawHosts.map((h, i) => ({
            id: (h.IsLocal ?? h.isLocal) ? 'local' : `host-${i}`,
            name: h.Name ?? h.name ?? '',
            thumbprint:
              h.SigningThumbprint ?? h.signingThumbprint ?? h.EncryptionThumbprint ?? h.encryptionThumbprint ?? '',
            isLocal: Boolean(h.IsLocal ?? h.isLocal),
            isOwner: Boolean(h.IsOwner ?? h.isOwner ?? false)
          }))
        : [];
      const guardian = detail.vtpm.LocalGuardianName ?? detail.vtpm.localGuardianName ?? '';
      appCtx.state.vtpmByVm[vmId] = {
        kpConfigured: Boolean(detail.vtpm.KeyProtectorConfigured ?? detail.vtpm.keyProtectorConfigured),
        hasPreviousKey: Boolean(detail.vtpm.HasPreviousKey ?? detail.vtpm.hasPreviousKey),
        localGuardianName: guardian,
        boundHost: guardian ? tf('{0}（当前宿主机）', guardian) : authHosts[0]?.name || '',
        authorizedHosts: authHosts,
        signingThumbprint: detail.vtpm.LocalSigningThumbprint ?? detail.vtpm.localSigningThumbprint ?? '',
        keyReadError: String(detail.vtpm.KeyReadError ?? detail.vtpm.keyReadError ?? ''),
        guestStateDescription: String(detail.vtpm.GuestStateDescription ?? detail.vtpm.guestStateDescription ?? ''),
        guestStateFile:
          detail.vtpm.GuestStateFile ?? detail.vtpm.guestStateFile ?? detail.vtpm.GuestStateDescription ?? detail.vtpm.guestStateDescription ?? ''
      };
    }

    appCtx.state.pcieDevicesByVm[vmId] = structuredClone(detail.pcieDevices || []);
    if (detail.pcie) {
      const bootAvailRaw = detail.pcie.BootPciExpressAvailable ?? detail.pcie.bootPciExpressAvailable;
      appCtx.state.pcieSettingsByVm[vmId] = {
        emulationEnabled: Boolean(detail.pcie.EmulationEnabled ?? detail.pcie.emulationEnabled ?? true),
        topology: String(detail.pcie.Topology ?? detail.pcie.topology ?? '0'),
        bootVpci: Boolean(detail.pcie.BootPciExpress ?? detail.pcie.bootPciExpress ?? false),
        bootVpciAvailable: bootAvailRaw !== false
      };
    } else if (appCtx.state.pcieSettingsByVm[vmId]) {
      appCtx.state.pcieSettingsByVm[vmId].bootVpciAvailable = false;
    }

    const res = detail.displayResolution;
    const rawResType = res?.ResolutionType ?? res?.resolutionType;
    const resType = rawResType == null ? null : Number(rawResType);
    const resW = res?.Width ?? res?.width;
    const resH = res?.Height ?? res?.height;
    let resolutionText = t('默认');
    let resolutionKnown = Boolean(res);
    if (!res) {
      resolutionKnown = false;
    } else if (resType === 3 && resW && resH) {
      resolutionText = `${resW} x ${resH}`;
    } else if (resType === 2 && resW && resH) {
      resolutionText = tf('最大分辨率（{0} x {1}）', resW, resH);
    } else if (resType === 4 || resType === 0) {
      resolutionText = t('默认');
    } else if (resType === null) {
      resolutionKnown = false;
    } else if (Number.isFinite(resType)) {
      resolutionText = resW && resH
        ? tf('当前策略 {0}（{1} x {2}）', resType, resW, resH)
        : tf('当前策略 {0}', resType);
      resolutionKnown = false;
    }

    const toNullableBool = (v) => (v === null || v === undefined ? null : Boolean(v));
    const sec = detail.sec || {};
    const vtpm = detail.vtpm || {};
    const consoleFeatures = detail.consoleFeatures || {};
    const rawBindHostTpm = vtpm.BindToHostTpm ?? vtpm.bindToHostTpm;
    const rawVbsOptOut = vtpm.VirtualizationBasedSecurityOptOut ?? vtpm.virtualizationBasedSecurityOptOut;
    const rawMigDis = vtpm.MigrationDisabled ?? vtpm.migrationDisabled;
    const rawMigPol = vtpm.MigratablePolicy ?? vtpm.migratablePolicy;
    const rawSbTplId = String(sec.SecureBootTemplateId ?? sec.secureBootTemplateId ?? '').trim();
    const vmAdv = {
      secureBoot: Boolean(sec.SecureBootEnabled ?? sec.secureBootEnabled),
      secureBootTemplate: resolveSecureBootTemplateLabel(
        rawSbTplId,
        detail.secureBootTemplates || appCtx.serverAdapter.state.secureBootTemplates
      ),
      secureBootTemplateId: rawSbTplId,
      tpmEnabled: Boolean(vtpm.TpmEnabled ?? vtpm.tpmEnabled ?? sec.TpmEnabled ?? sec.tpmEnabled),
      encryptState: Boolean(vtpm.EncryptEnabled ?? vtpm.encryptEnabled ?? sec.EncryptEnabled ?? sec.encryptEnabled),
      shielding: Boolean(vtpm.Shielded ?? vtpm.shielded ?? sec.Shielded ?? sec.shielded),
      bindHostTpm: toNullableBool(rawBindHostTpm),
      vbsOptOut: toNullableBool(rawVbsOptOut),
      migratableDisabled: rawMigDis !== undefined && rawMigDis !== null
        ? Boolean(rawMigDis)
        : rawMigPol !== undefined && rawMigPol !== null
          ? Number(rawMigPol) === 1
          : null,
      fullScsi: detail.allowFullScsiCommandSet != null ? Boolean(detail.allowFullScsiCommandSet) : false,
      numLock: detail.numLock != null ? Boolean(detail.numLock) : false,
      consoleSupport:
        detail.consoleSupportEnabled != null ? Boolean(detail.consoleSupportEnabled) : false,
      consoleClipboard: (consoleFeatures.Clipboard ?? consoleFeatures.clipboard) !== false,
      consoleAudioOutput: (consoleFeatures.AudioOutput ?? consoleFeatures.audioOutput) !== false,
      consoleAudioInput: (consoleFeatures.AudioInput ?? consoleFeatures.audioInput) !== false,
      resolution: resolutionText,
      resolutionKnown,
      resolutionType: resType,
      lockOnDisconnect: detail.lockOnDisconnect != null ? Boolean(detail.lockOnDisconnect) : false,
      hibernation: detail.enableHibernation != null ? Boolean(detail.enableHibernation) : false,
      turnOffOnRestart: detail.turnOffOnGuestRestart != null ? Boolean(detail.turnOffOnGuestRestart) : false,
      batteryPassthrough: Boolean(detail.battery?.Enabled ?? detail.battery?.enabled),
      secAvailable: detail.sec != null,
      batteryAvailable: detail.battery != null && (detail.battery.Available ?? detail.battery.available) !== false,
      hibernationAvailable: detail.enableHibernation !== null && detail.enableHibernation !== undefined,
      turnOffOnRestartAvailable: detail.turnOffOnGuestRestart !== null && detail.turnOffOnGuestRestart !== undefined,
      consoleSupportAvailable: detail.consoleSupportEnabled !== null && detail.consoleSupportEnabled !== undefined,
      lockOnDisconnectAvailable: detail.lockOnDisconnect !== null && detail.lockOnDisconnect !== undefined,
      fullScsiAvailable: detail.allowFullScsiCommandSet !== null && detail.allowFullScsiCommandSet !== undefined,
      numLockAvailable: detail.numLock !== null && detail.numLock !== undefined
    };
    const prevAdvForVm = appCtx.state.advSettingsByVm?.[vmId];
    const pendingAdvKeys = appCtx.getVmPendingAdvKeys?.(vmId);
    const hasWriteInFlight = Boolean(appCtx.hasVmWriteInFlight?.(vmId));
    if (prevAdvForVm && pendingAdvKeys && pendingAdvKeys.size > 0) {
      for (const pendingKey of pendingAdvKeys) {
        if (pendingKey in prevAdvForVm) {
          vmAdv[pendingKey] = prevAdvForVm[pendingKey];
        }
      }
    }
    appCtx.state.advSettingsByVm[vmId] = vmAdv;
    if (detail.procStates) appCtx.state.procStatesByVm[vmId] = detail.procStates;
    if (detail.memStates) appCtx.state.memStatesByVm[vmId] = detail.memStates;
    const syncedRevision = String(detail.vmRevision ?? detail.conditions?.vmRevision ?? '').trim();
    if (syncedRevision) {
      detail.vmRevision = syncedRevision;
      if (vm) vm.vmRevision = syncedRevision;
    }

    if (!isSelected) return true;

    const switchedVm = appCtx.state._hydratedVmId !== vmId;
    appCtx.state._hydratedVmId = vmId;
    appCtx.state.storageItems = structuredClone(detail.storageItems || []);
    appCtx.state.bootEntries = structuredClone(detail.bootEntries || []);
    appCtx.state.checkpointNodes = structuredClone(detail.checkpointNodes || []);
    appCtx.state.checkpointEnabled = detail.checkpointsEnabled !== false;
    if (!appCtx.state.checkpointNodes.some((n) => n.id === appCtx.state.checkpointSelectedId)) {
      const curNode =
        appCtx.state.checkpointNodes.find((n) => n.isCurrent || n.type === 'Current') ||
        appCtx.state.checkpointNodes[appCtx.state.checkpointNodes.length - 1];
      appCtx.state.checkpointSelectedId = curNode?.id || '';
    }
    if (switchedVm || !hasWriteInFlight) {
      appCtx.state.advSettings = structuredClone(vmAdv);
    } else if (pendingAdvKeys && pendingAdvKeys.size > 0) {
      const mergedAdv = structuredClone(vmAdv);
      for (const pendingKey of pendingAdvKeys) {
        if (appCtx.state.advSettings && pendingKey in appCtx.state.advSettings) {
          mergedAdv[pendingKey] = appCtx.state.advSettings[pendingKey];
        }
      }
      appCtx.state.advSettings = mergedAdv;
    }

    if (detail.procRaw) {
      const pr = detail.procRaw;
      const computeObj = {
        Count: Number(pr.Count ?? vm?.cores ?? 1),
        Reservation: Number(pr.Reservation ?? 0) / 1000,
        Limit: Math.min(100, Number(pr.Limit ?? 100000) / 1000),
        RelativeWeight: Number(pr.RelativeWeight ?? 100)
      };
      const curComp = appCtx.state.computeByVm[vmId];
      const compClean =
        !curComp ||
        switchedVm ||
        (curComp.draft.Count === curComp.saved.Count &&
          curComp.draft.Reservation === curComp.saved.Reservation &&
          curComp.draft.Limit === curComp.saved.Limit &&
          curComp.draft.RelativeWeight === curComp.saved.RelativeWeight);
      if (compClean) {
        appCtx.state.computeByVm[vmId] = { saved: { ...computeObj }, draft: { ...computeObj } };
      } else {
        appCtx.state.computeByVm[vmId].saved = { ...computeObj };
      }

      for (const secDef of PROCESSOR_SECTIONS) {
        for (const f of secDef.fields || []) {
          if (!(f.id in pr)) continue;
          const rawVal = pr[f.id];
          let nextVal;
          if (f.kind === 'toggle') {
            nextVal = Boolean(rawVal);
          } else if (f.id === 'Reservation' || f.id === 'Limit') {
            nextVal = rawVal == null ? '' : String(Math.min(100, Number(rawVal) / 1000));
          } else {
            nextVal = rawVal == null ? '' : String(rawVal);
          }
          const wasDirty = !switchedVm && f.savedValue !== undefined && f.value !== f.savedValue;
          f.savedValue = nextVal;
          if (!wasDirty) f.value = nextVal;
        }
      }

      const isaObj = {
        nested: Boolean(pr.ExposeVirtualizationExtensions),
        legacyOs: Boolean(pr.CompatibilityForOlderOperatingSystemsEnabled),
        migrationEnabled: Boolean(pr.CompatibilityForMigrationEnabled),
        migrationMode: String(pr.CompatibilityForMigrationMode || 'MinimumFeatureSet'),
        cpuBrand: String(pr.CpuBrandString || '')
      };
      const curIsa = appCtx.state.isaByVm[vmId];
      const isaClean =
        !curIsa ||
        switchedVm ||
        (curIsa.draft.nested === curIsa.saved.nested &&
          curIsa.draft.legacyOs === curIsa.saved.legacyOs &&
          curIsa.draft.migrationEnabled === curIsa.saved.migrationEnabled &&
          curIsa.draft.migrationMode === curIsa.saved.migrationMode &&
          curIsa.draft.cpuBrand === curIsa.saved.cpuBrand);
      if (isaClean) {
        appCtx.state.isaByVm[vmId] = { saved: { ...isaObj }, draft: { ...isaObj } };
      } else {
        appCtx.state.isaByVm[vmId].saved = { ...isaObj };
      }
    }

    const mmioSrc = detail.mmioRaw || detail.mmio || null;
    if (detail.memRaw || mmioSrc) {
      const mr = detail.memRaw || {};
      for (const secDef of MEMORY_SECTIONS) {
        const isMmioSec = secDef.titleEnShort === 'MMIO';
        const srcObj = isMmioSec && mmioSrc ? mmioSrc : mr;
        for (const f of secDef.fields || []) {
          const camelKey = f.id.charAt(0).toLowerCase() + f.id.slice(1);
          const hasPascal = f.id in srcObj;
          const hasCamel = camelKey in srcObj;
          if (!hasPascal && !hasCamel) continue;
          const rawVal = hasPascal ? srcObj[f.id] : srcObj[camelKey];
          const nextVal = f.kind === 'toggle' ? Boolean(rawVal) : rawVal == null ? '' : String(rawVal);
          const wasDirty = !switchedVm && f.savedValue !== undefined && f.value !== f.savedValue;
          f.savedValue = nextVal;
          if (!wasDirty) f.value = nextVal;
        }
      }
      saveMemorySectionFieldsToVm(vm);
    }

    if (detail.affinityState) {
      const applied = detail.affinityState.AppliedProcessors ?? detail.affinityState.appliedProcessors;
      const saved = detail.affinityState.SavedProcessors ?? detail.affinityState.savedProcessors;
      const affRaw =
        Array.isArray(applied) && applied.length > 0
          ? applied
          : Array.isArray(saved)
            ? saved
            : [];
      appCtx.state.affinityReselectByVm[vmId] = Boolean(
        detail.affinityState.ReselectionRequired ?? detail.affinityState.reselectionRequired ?? false
      );
      const nextAff = Array.isArray(affRaw) ? affRaw.map((n) => Number(n)).filter(Number.isFinite) : [];
      const affClean =
        switchedVm ||
        !appCtx.state.savedAffinityMask ||
        (appCtx.state.affinityMask?.size === appCtx.state.savedAffinityMask.size &&
          Array.from(appCtx.state.affinityMask).every((x) => appCtx.state.savedAffinityMask.has(x)));
      appCtx.state.savedAffinityMask = new Set(nextAff);
      if (affClean) {
        appCtx.state.affinityMask = new Set(nextAff);
      }
    }

    return true;
  }

  function updateRemoteNavIndicator(st) {
    const dot = document.getElementById('navRemoteDot');
    const item = document.getElementById('navRemoteItem');
    if (!dot) return;
    dot.classList.remove('is-live', 'is-connecting', 'is-error');
    if (st.mode === 'live' && st.status === 'connected') {
      dot.hidden = false;
      dot.classList.add('is-live');
      if (item) item.title = tf('远程（已连接 {0}）', st.serverUrl);
    } else if (st.status === 'connecting') {
      dot.hidden = false;
      dot.classList.add('is-connecting');
      if (item) item.title = t('远程（正在连接宿主机）');
    } else if (st.status === 'error') {
      dot.hidden = false;
      dot.classList.add('is-error');
      if (item) item.title = t('远程（连接失败，当前保持演示模式）');
    } else {
      dot.hidden = true;
      if (item) item.title = t('远程（当前为演示模式）');
    }
  }

  function syncTelemetryTarget() {
    if (!appCtx.serverAdapter.isLive) return;
    const vm = getVm();
    if (appCtx.state.navTarget === 'host') {
      const runningIds = appCtx.activeVms.filter((v) => v.running && v.id).map((v) => v.id);
      void appCtx.serverAdapter.syncTelemetrySubscription({ host: true, vmIds: runningIds });
    } else if (appCtx.state.navTarget === 'vm') {
      const vmIds = vm && vm.id && !vm._empty ? [vm.id] : [];
      void appCtx.serverAdapter.syncTelemetrySubscription({ host: appCtx.serverAdapter.hasToolset('host') && vmIds.length === 0, vmIds });
    }
  }

  async function safeLoadVmDetails(vmId, force = false) {
    if (!vmId || !appCtx.serverAdapter.isLive) return null;
    try {
      return await appCtx.serverAdapter.loadVmDetails(vmId, force);
    } catch (err) {
      appCtx.showNotice(err, 'error', { fallback: t('读取虚拟机详情失败') });
      return null;
    }
  }

  function syncVmNetworkAdaptersState(vmId, nextAdapters) {
    const prevList = Array.isArray(appCtx.state.networkAdaptersByVm[vmId]) ? appCtx.state.networkAdaptersByVm[vmId] : [];
    const prevUiByKey = new Map(prevList.map((a) => [String(a.deviceId || a.id || a.key || ''), { expanded: Boolean(a.expanded), activeSubTab: a.activeSubTab }]));
    appCtx.state.networkAdaptersByVm[vmId] = (Array.isArray(nextAdapters) ? nextAdapters : []).map((a) => {
      const k = String(a.deviceId || a.id || a.key || '');
      const keep = prevUiByKey.get(k);
      return keep ? { ...a, expanded: keep.expanded, activeSubTab: keep.activeSubTab || a.activeSubTab } : a;
    });
  }

  function applyLiveVmListToUi(vms) {
    const prevSelectedId = appCtx.state.selectedVmId;
    appCtx.activeVms = Array.isArray(vms) ? vms : [];
    const changedStateIds = new Set();
    const seenIds = new Set();
    for (const vm of appCtx.activeVms) {
      if (!vm?.id) continue;
      seenIds.add(vm.id);
      const nextState = normalizeVmState(vm.state ?? vm.stateRaw);
      const prevState = prevVmStateById.get(vm.id);
      if (prevState !== undefined && prevState !== nextState) {
        changedStateIds.add(vm.id);
      }
      prevVmStateById.set(vm.id, nextState);
    }
    for (const oldId of Array.from(prevVmStateById.keys())) {
      if (!seenIds.has(oldId)) {
        prevVmStateById.delete(oldId);
        pendingStateRefreshVmIds.delete(oldId);
      }
    }
    if (appCtx.serverAdapter.isLive) appCtx.state.hasLoadedLiveVms = true;
    if (!appCtx.activeVms.some((v) => v.id === appCtx.state.selectedVmId)) {
      appCtx.state.selectedVmId = appCtx.activeVms[0]?.id || '';
    }
    const switchedSelection = prevSelectedId !== appCtx.state.selectedVmId || appCtx.state._hydratedVmId !== appCtx.state.selectedVmId;
    const selectedStateChanged = Boolean(appCtx.state.selectedVmId && changedStateIds.has(appCtx.state.selectedVmId));
    appCtx.activeVms.forEach((vm) => {
      const cachedDetail = appCtx.serverAdapter.state.vmDetailsByVm?.[vm.id];
      if (Array.isArray(cachedDetail?.gpus)) {
        vm.gpus = cachedDetail.gpus;
        vm.gpuText = cachedDetail.gpus[0]?.title || '';
      }
      appCtx.state.gpuAssignmentsByVm[vm.id] = vm.gpus || [];
      if (cachedDetail?.storageItems?.length) {
        vm.disks = cachedDetail.disks || vm.disks;
        vm.storageItems = cachedDetail.storageItems;
        appCtx.state.storageItemsByVm[vm.id] = structuredClone(cachedDetail.storageItems);
      } else {
        appCtx.state.storageItemsByVm[vm.id] = vm.storageItems?.length ? vm.storageItems : vm.disks || [];
      }
      if (Array.isArray(cachedDetail?.networkAdapters) && cachedDetail.networkAdapters.length > 0) {
        const merged = cachedDetail.networkAdapters.map((det) => {
          const live = (vm.adapters || []).find((a) => (a.deviceId || a.id) === (det.deviceId || det.id));
          return live ? { ...det, ips: live.ips, ipv4: live.ipv4, ipv6: live.ipv6, sendRate: live.sendRate, recvRate: live.recvRate, txRate: live.txRate, rxRate: live.rxRate, sendPts: live.sendPts, recvPts: live.recvPts } : det;
        });
        vm.adapters = merged;
      }
      syncVmNetworkAdaptersState(vm.id, vm.adapters);
    });
    if (appCtx.serverAdapter.isLive) {
      appCtx.hostMod?.applyLiveHostTelemetry?.({
        liveVms: appCtx.activeVms,
        sys: {
          runningVmCount: appCtx.activeVms.filter((v) => v.running).length,
          totalVmCount: appCtx.activeVms.length,
          vmAllocatedRamGb: Number(appCtx.activeVms.reduce((sum, v) => sum + (v.running ? v.memoryGb || 0 : 0), 0).toFixed(1)),
          vmAllocatedVcpu: appCtx.activeVms.reduce((sum, v) => sum + (v.running ? v.cores || 0 : 0), 0)
        }
      });
    }
    syncTelemetryTarget();
    if (appCtx.serverAdapter.isLive && appCtx.state.selectedVmId) {
      applyVmDetailToState(appCtx.state.selectedVmId);
      const curVm = getVm();
      if (curVm && !curVm._empty) {
        if (selectedStateChanged) pendingStateRefreshVmIds.add(curVm.id);
        void safeLoadVmDetails(curVm.id, selectedStateChanged);
      }
    }
    if (!appCtx.renamingVmId && !appCtx.renamingGroupId) appCtx.renderVmList();
    appCtx.syncVmAddVisibility();
    appCtx.renderDashboardSummary();
    const editingCheckpointUi =
      appCtx.state.activeTabKey === 'checkpoints' &&
      Boolean(appCtx.state.checkpointMenuOpenId || appCtx.state.checkpointRenaming || appCtx.state.checkpointConfirmDeleteId);
    const skipSettingsRebuild =
      !selectedStateChanged &&
      !switchedSelection &&
      appCtx.state.activeTabKey !== 'overview' &&
      (Boolean(appCtx.hasVmWriteInFlight?.(appCtx.state.selectedVmId)) ||
        isUserInteractingInSettingsHost() ||
        hasDirtyVmFormEdits(appCtx.state.selectedVmId));
    if (appCtx.state.navTarget === 'vm' && !editingCheckpointUi && !skipSettingsRebuild) {
      renderWorkspacePreservingScroll();
    }
  }

  Object.assign(appCtx, {
    KNOWN_SB_TEMPLATES,
    activateDemoVm,
    applyVmDetailToState,
    ensureMemoryStateForVm,
    getEffectiveVmCores,
    getVm,
    getVmDetail,
    hydrateDemoVms,
    safeLoadVmDetails,
    saveMemorySectionFieldsToVm,
    syncDemoVmDetailConditions,
    syncTelemetryTarget,
    updateRemoteNavIndicator
  });

  function mount() {
    appCtx.serverAdapter = createServerAdapter({
      getSyncContext: () => {
        const vmId = appCtx.state.selectedVmId || '';
        const editingCp =
          appCtx.state.activeTabKey === 'checkpoints' &&
          Boolean(appCtx.state.checkpointMenuOpenId || appCtx.state.checkpointRenaming || appCtx.state.checkpointConfirmDeleteId);
        const busyVm =
          Boolean(vmId && appCtx.hasVmWriteInFlight?.(vmId)) ||
          isUserInteractingInSettingsHost() ||
          hasDirtyVmFormEdits(vmId) ||
          editingCp;
        return {
          navTarget: appCtx.state.navTarget,
          selectedVmId: vmId,
          hostActiveTab: appCtx.hostMod?.getActiveHostTab?.() || null,
          hostOverviewResource: appCtx.hostMod?.getActiveOverviewResource?.() || null,
          skipDetailPoll: busyVm
        };
      },
      onStatusChange: (st) => {
        if (st.status === 'connecting') appCtx.consoleCtrl?.close();
        updateRemoteNavIndicator(st);
        if (appCtx.state.navTarget === 'remote') {
          const pageRemote = document.getElementById('pageRemote');
          if (pageRemote) renderRemotePage(pageRemote, appCtx.serverAdapter);
        }
      },
      onVmsUpdated: (vms) => {
        applyLiveVmListToUi(vms);
      },
      onVmOverviewUpdated: (vm) => {
        requestAnimationFrame(() => {
          if (!appCtx.serverAdapter.isLive || appCtx.state.navTarget !== 'vm' ||
              appCtx.state.activeTabKey !== 'overview' || getVm() !== vm || getVmDetail(vm.id)) return;
          appCtx.state.gpuAssignmentsByVm[vm.id] = vm.gpus || [];
          renderWorkspacePreservingScroll();
        });
      },
      onVmDetailsUpdated: (vmId, detail) => {
        const wasUnHydrated = appCtx.state._hydratedVmId !== vmId;
        const forcedByStateChange = pendingStateRefreshVmIds.delete(vmId);
        applyVmDetailToState(vmId, detail);
        if (vmId === appCtx.state.selectedVmId) {
          if (!appCtx.renamingVmId && !appCtx.renamingGroupId) appCtx.renderVmList();
          appCtx.renderDashboardSummary();
          const editingCheckpointUi =
            appCtx.state.activeTabKey === 'checkpoints' &&
            Boolean(appCtx.state.checkpointMenuOpenId || appCtx.state.checkpointRenaming || appCtx.state.checkpointConfirmDeleteId);
          const skipSettingsRebuild =
            !forcedByStateChange &&
            !wasUnHydrated &&
            appCtx.state.activeTabKey !== 'overview' &&
            (Boolean(appCtx.hasVmWriteInFlight?.(vmId)) ||
              isUserInteractingInSettingsHost() ||
              hasDirtyVmFormEdits(vmId) ||
              appCtx.state.activeTabKey === 'processor' ||
              appCtx.state.activeTabKey === 'memory');
          if (appCtx.state.navTarget === 'vm' && !editingCheckpointUi && !skipSettingsRebuild) {
            renderWorkspacePreservingScroll();
          }
        }
      },
      onHostUpdated: (snapshot) => {
        if (snapshot?.sys) {
          if (snapshot.sys.threads) appCtx.state.hostLogicalCores = snapshot.sys.threads;
          if (snapshot.sys.cpu) appCtx.state.hostCpuModel = snapshot.sys.cpu;
        }
        if (typeof appCtx.syncLiveVmGroups === 'function' && snapshot?.vmGroups) {
          appCtx.syncLiveVmGroups(snapshot.vmGroups);
        }
        appCtx.loadHostMod().then((mod) => {
          if (snapshot !== appCtx.serverAdapter.state.liveHostSnapshot) return;
          mod.applyLiveHostSnapshot(snapshot);
          mod.setHostActionHandler((action, payload) => appCtx.serverAdapter.executeHostAction(action, payload));
          mod.setHostFsPicker((pickerOpts) => openHostFsPicker({ client: appCtx.serverAdapter.client, ...pickerOpts }));
        });
      },
      onHostTelemetryTick: (snapshot) => {
        appCtx.hostMod?.applyLiveHostTelemetry?.(snapshot);
      },
      onVmTelemetryTick: () => {
        if (appCtx.state.navTarget === 'vm') {
          appCtx.renderDashboardSummary();
          if (appCtx.state.activeTabKey === 'overview') appCtx.renderOverview();
        }
      },
      onModeSwitched: (nextMode, meta) => {
        appCtx.consoleCtrl?.close();
        appCtx.extensions?.start();
        prevVmStateById.clear();
        pendingStateRefreshVmIds.clear();
        if (typeof appCtx.clearLiveVmScreenshotCache === 'function') {
          appCtx.clearLiveVmScreenshotCache();
        }
        appCtx.renderPageTabs();
        if (nextMode === 'demo') {
          if (typeof appCtx.resetDemoVmGroups === 'function') appCtx.resetDemoVmGroups();
          const activePreset = getActiveFixturePresetId();
          appCtx.activeVms = activePreset === 'default'
            ? structuredClone(VM_ITEMS)
            : createDemoVmsForFixture(activePreset);
          const prefId = appCtx.fixtureTransport?.defaultVmId;
          appCtx.state.selectedVmId =
            (prefId && appCtx.activeVms.some((v) => v.id === prefId) ? prefId : '') ||
            appCtx.activeVms[0]?.id ||
            'vm-test';
          appCtx.state.demoVmDetailsByVm = {};
          if (appCtx.serverAdapter?.state) appCtx.serverAdapter.state.vmDetailsByVm = {};
          appCtx.state.hostLogicalCores = appCtx.fixtureTransport?.host?.logicalCores || 12;
          appCtx.state.hostCpuModel = appCtx.fixtureTransport?.host?.cpuModel || '';
          appCtx.state.vmAddHostArch = appCtx.fixtureTransport?.host?.isArm64 === false ? 'x64' : 'arm64';
          appCtx.state._hydratedVmId = '';
          appCtx.state.bootEntriesByVm = {};
          appCtx.state.checkpointNodesByVm = {};
          appCtx.state.checkpointEnabledByVm = {};
          appCtx.state.advSettingsByVm = {};
          appCtx.state.gpuAssignmentsByVm = structuredClone(appCtx.demoSnapshots.gpuAssignmentsByVm);
          appCtx.state.storageItemsByVm = structuredClone(appCtx.demoSnapshots.storageItemsByVm);
          appCtx.state.networkAdaptersByVm = structuredClone(appCtx.demoSnapshots.networkAdaptersByVm);
          appCtx.state.computeByVm = structuredClone(appCtx.demoSnapshots.computeByVm);
          appCtx.state.memoryByVm = {};
          appCtx.state.isaByVm = structuredClone(appCtx.demoSnapshots.isaByVm);
          appCtx.state.bootEntries = structuredClone(appCtx.demoSnapshots.bootEntries);
          appCtx.state.serialPortsByVm = structuredClone(appCtx.demoSnapshots.serialPortsByVm);
          appCtx.state.vtpmByVm = structuredClone(appCtx.demoSnapshots.vtpmByVm);
          appCtx.state.pcieDevicesByVm = structuredClone(appCtx.demoSnapshots.pcieDevicesByVm);
          appCtx.state.pcieSettingsByVm = structuredClone(appCtx.demoSnapshots.pcieSettingsByVm);
          appCtx.state.hostPcieDevices = null;
          appCtx.state.affinityMask = new Set([0, 1, 2, 3, 4, 5, 6, 7]);
          appCtx.state.savedAffinityMask = new Set(appCtx.state.affinityMask);
          appCtx.state.checkpointNodes = structuredClone(appCtx.demoSnapshots.checkpointNodes);
          appCtx.state.checkpointSelectedId = appCtx.demoSnapshots.checkpointSelectedId;
          appCtx.state.checkpointEnabled = appCtx.demoSnapshots.checkpointEnabled;
          appCtx.state.advSettings = structuredClone(appCtx.demoSnapshots.advSettings);
          for (const secDef of PROCESSOR_SECTIONS) {
            for (const f of secDef.fields || []) {
              const snapF = appCtx.demoSnapshots.processorFields[f.id];
              if (snapF) {
                f.value = snapF.value;
                f.savedValue = snapF.savedValue;
              }
            }
          }
          for (const secDef of MEMORY_SECTIONS) {
            for (const f of secDef.fields || []) {
              const snapF = appCtx.demoSnapshots.memoryFields[f.id];
              if (snapF) {
                f.value = snapF.value;
                f.savedValue = snapF.savedValue;
              }
            }
          }
          hydrateDemoVms(appCtx.activeVms);
          activateDemoVm(appCtx.state.selectedVmId);
          appCtx.hostMod?.resetHostToDemo?.();
          appCtx.renderVmList();
          appCtx.renderDashboardSummary();
          appCtx.renderActiveWorkspace();
          if (meta?.reason === 'unauthorized') {
            appCtx.showNotice(meta.error || t('访问口令或令牌无效，或会话已过期'), 'warning');
          } else {
            appCtx.showNotice(t('已切回演示模式'), 'info');
          }
        } else {
          const liveDetails = appCtx.serverAdapter?.state?.vmDetailsByVm;
          if (liveDetails && typeof liveDetails === 'object') {
            for (const key of Object.keys(liveDetails)) {
              if (liveDetails[key]?.isFixture) delete liveDetails[key];
            }
          }
          appCtx.state._hydratedVmId = '';
          appCtx.state.hostCpuModel = appCtx.serverAdapter.state.liveHostSnapshot?.sys?.cpu || '';
          appCtx.state.computeByVm = {};
          appCtx.state.isaByVm = {};
          appCtx.state.vtpmByVm = {};
          appCtx.state.pcieDevicesByVm = {};
          appCtx.state.pcieSettingsByVm = {};
          appCtx.state.serialPortsByVm = {};
          const brandField = appCtx.getProcessorField('CpuBrandString');
          if (brandField) {
            brandField.value = '';
            brandField.savedValue = '';
          }
          if (appCtx.state.selectedVmId) {
            applyVmDetailToState(appCtx.state.selectedVmId);
            const curVm = getVm();
            if (curVm && !curVm._empty) void safeLoadVmDetails(curVm.id);
          }
          syncTelemetryTarget();
          if (appCtx.state.navTarget === 'vm') appCtx.renderActiveWorkspace();
          appCtx.showNotice(tf('已连接到宿主机 {0}', appCtx.serverAdapter.state.serverUrl), 'success');
        }
      }
    });
  }

  return { mount };
}
