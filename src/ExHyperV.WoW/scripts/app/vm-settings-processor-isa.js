import { t, tf } from '../i18n.js';
import { PROCESSOR_SECTIONS } from '../ui-design-data.js';
import { getVmFieldCondition } from '../vm-conditions.js';
import { isVmVersionBelow } from '../vm-state.js';

export function renderProcessorInstructionSets({ appCtx, host, renderProcessorSection, sec }) {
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
    const revBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('isaRevertBtn'));
    const appBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('isaApplyBtn'));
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
      const revBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('isaRevertBtn'));
      const appBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('isaApplyBtn'));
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
