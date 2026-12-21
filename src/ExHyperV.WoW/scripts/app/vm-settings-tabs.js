import { createVmSettingsConsole } from './vm-settings-console.js';
import { createVmSettingsMemory } from './vm-settings-memory.js';
import { t, tk } from '../i18n.js';
import { INITIAL_VTPM_BY_VM } from '../ui-design-data.js';
import { renderSchemaToggleCardsHtml, resolveSchemaFieldCondition } from '../ui-schema-renderer.js';
import { getVmFieldCondition } from '../vm-conditions.js';

export function createVmSettingsTabs(appCtx) {

  const { renderMemorySection } = createVmSettingsMemory({ appCtx });

  // 高级 -> 引导顺序 (进入默认选中首项，单击切换选中，按住拖拽调整顺序且标记跟随)
  function renderBootTab(host) {
    const flipReorder = (mutateFn) => {
      const before = new Map();
      host.querySelectorAll('[data-boot-id]').forEach((el) => {
        const r = el.getBoundingClientRect();
        before.set(el.dataset.bootId, { x: r.left, y: r.top });
      });

      mutateFn();
      renderBootTab(host);

      host.querySelectorAll('[data-boot-id]').forEach((el) => {
        const old = before.get(el.dataset.bootId);
        if (!old) return;
        const r = el.getBoundingClientRect();
        const dx = old.x - r.left;
        const dy = old.y - r.top;
        if (Math.abs(dx) > 0.5 || Math.abs(dy) > 0.5) {
          el.style.transition = 'none';
          el.style.transform = `translate(${dx}px, ${dy}px)`;
          el.getBoundingClientRect();
          el.style.transition = 'transform 280ms cubic-bezier(0.2, 0.85, 0.25, 1)';
          el.style.transform = '';
        }
      });
    };

    const vm = appCtx.getVm();
    const targetVmId = vm && !vm._empty ? vm.id : '';
    const persistBootOrder = (prevEntries) => {
      if (targetVmId) {
        appCtx.state.bootEntriesByVm[targetVmId] = structuredClone(appCtx.state.bootEntries);
      }
      if (!appCtx.serverAdapter.isLive || !targetVmId) {
        appCtx.showNotice(t('已应用'));
        return;
      }
      const savingMap = (appCtx.state._bootSavingByVm ||= {});
      if (savingMap[targetVmId]) return;
      savingMap[targetVmId] = true;
      const nextEntries = structuredClone(appCtx.state.bootEntries);
      const endWrite = appCtx.beginVmWrite?.(targetVmId);
      const isStillOnBootTab = () =>
        appCtx.getVm()?.id === targetVmId &&
        appCtx.state.navTarget === 'vm' &&
        appCtx.state.activeTabKey === 'advanced' &&
        appCtx.state.advancedSubKey === 'boot';
      Promise.resolve()
        .then(() => appCtx.serverAdapter.saveVmBootOrder(targetVmId, nextEntries))
        .then(() => appCtx.showNotice(t('已应用')))
        .catch((err) => {
          appCtx.state.bootEntriesByVm[targetVmId] = structuredClone(prevEntries);
          if (appCtx.getVm()?.id === targetVmId) {
            appCtx.state.bootEntries = structuredClone(prevEntries);
          }
          if (isStillOnBootTab()) renderBootTab(host);
          appCtx.showNotice(err, 'error', { fallback: t('保存启动顺序失败') });
        })
        .finally(() => {
          delete savingMap[targetVmId];
          endWrite?.();
        });
    };

    if (!Array.isArray(appCtx.state.bootEntries) || appCtx.state.bootEntries.length === 0) {
      appCtx.state.selectedBootId = null;
      appCtx.state._selectedBootVmId = targetVmId;
      host.innerHTML = '<div class="boot-cascade-list"></div>';
      return;
    }

    if (appCtx.state._selectedBootVmId !== targetVmId) {
      appCtx.state._selectedBootVmId = targetVmId;
      appCtx.state.selectedBootId = null;
    }
    let selectedBootId = appCtx.state.selectedBootId;
    if (!selectedBootId || !appCtx.state.bootEntries.some((b) => b.id === selectedBootId)) {
      selectedBootId = appCtx.state.bootEntries[0].id;
      appCtx.state.selectedBootId = selectedBootId;
    }

    const isGen1Boot = vm?.generation === 1 || vm?.gen === 1;
    const bootDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const bootCond = getVmFieldCondition(vm, bootDetail, 'Boot.BootOrder', () => ({
      canModify: isGen1Boot ? appCtx.isVmPoweredOff(vm) : appCtx.isVmPoweredOffOrRunning(vm),
      reason: isGen1Boot ? t('请先关闭虚拟机') : t('虚拟机处于关机或运行状态时才能修改此项')
    }));
    const bootLocked = !bootCond.canModify;
    const bootLockTitle = (bootCond.source === 'server' && bootCond.reason) ? bootCond.reason : (bootCond.reason || (isGen1Boot ? t('请先关闭虚拟机') : t('虚拟机处于关机或运行状态时才能修改此项')));
    const itemsHtml = appCtx.state.bootEntries
      .map((b, idx) => {
        const isSelected = b.id === selectedBootId;

        return `
          <div class="boot-cascade-row" data-boot-row="${idx}">
            <div class="boot-order-item${isSelected ? ' is-selected' : ''}${bootLocked ? ' is-locked' : ''}" data-boot-id="${appCtx.escapeHtmlText(b.id)}" data-boot-idx="${idx}" ${bootLocked ? `title="${appCtx.escapeHtmlText(bootLockTitle)}"` : ''}>
              <span class="fi boot-order-icon">${b.glyph}</span>
              <div class="boot-order-text">
                <span class="boot-order-name">${appCtx.escapeHtmlText(t(b.name))}</span>
                <span class="boot-order-desc">${appCtx.escapeHtmlText(t(b.description))}</span>
              </div>
              <span class="fi boot-order-handle" aria-hidden="true">&#xE700;</span>
            </div>
          </div>
        `;
      })
      .join('');

    host.innerHTML = `
      <div class="boot-cascade-list">
        <div class="boot-order-group">${itemsHtml}</div>
      </div>
    `;

    if (bootLocked) return;

    const selectBootCard = (bootId) => {
      appCtx.state.selectedBootId = bootId;
      host.querySelectorAll('[data-boot-id]').forEach((el) => {
        el.classList.toggle('is-selected', el.getAttribute('data-boot-id') === bootId);
      });
    };

    host.querySelectorAll('[data-boot-idx]').forEach((card) => {
      const startIdx = Number(card.getAttribute('data-boot-idx'));
      card.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || (targetVmId && appCtx.state._bootSavingByVm?.[targetVmId])) return;

        const bootId = card.getAttribute('data-boot-id');
        if (bootId) selectBootCard(bootId);

        const startY = e.clientY;
        let dragging = false;
        let currentIdx = startIdx;
        const rows = Array.from(host.querySelectorAll('[data-boot-row]'));
        const rects = rows.map((r) => r.getBoundingClientRect());
        const stride = rects.length > 1 ? rects[1].top - rects[0].top : rects[0].height + 10;
        const minDy = -startIdx * stride;
        const maxDy = (appCtx.state.bootEntries.length - 1 - startIdx) * stride;

        const onMove = (ev) => {
          if (ev.pointerId !== e.pointerId) return;
          const rawDy = ev.clientY - startY;
          if (!dragging && Math.abs(rawDy) < 5) return;

          if (!dragging) {
            dragging = true;
            card.setPointerCapture(e.pointerId);
            card.classList.add('is-dragging');
            card.style.transition = 'none';
          }

          const dy = Math.max(minDy, Math.min(maxDy, rawDy));
          card.style.transform = `translateY(${dy}px) scale(1.012)`;
          const targetIdx = Math.max(0, Math.min(appCtx.state.bootEntries.length - 1, startIdx + Math.round(dy / stride)));

          if (targetIdx !== currentIdx) {
            currentIdx = targetIdx;
            rows.forEach((row, i) => {
              if (i === startIdx) return;
              let shift = 0;
              if (startIdx < currentIdx && i > startIdx && i <= currentIdx) shift = -stride;
              else if (startIdx > currentIdx && i >= currentIdx && i < startIdx) shift = stride;
              const inner = row.querySelector('[data-boot-id]');
              if (inner) {
                inner.style.transition = 'transform 200ms cubic-bezier(0.2, 0.85, 0.25, 1)';
                inner.style.transform = shift ? `translateY(${shift}px)` : '';
              }
            });
          }
        };

        const detachPointerListeners = () => {
          window.removeEventListener('pointermove', onMove);
          window.removeEventListener('pointerup', onUp);
          window.removeEventListener('pointercancel', onCancel);
        };

        const onUp = (ev) => {
          if (ev.pointerId !== e.pointerId) return;
          detachPointerListeners();

          if (!dragging) {
            return;
          }

          card.classList.remove('is-dragging');
          if (currentIdx !== startIdx) {
            const prevEntries = structuredClone(appCtx.state.bootEntries);
            flipReorder(() => {
              const [moved] = appCtx.state.bootEntries.splice(startIdx, 1);
              appCtx.state.bootEntries.splice(currentIdx, 0, moved);
              appCtx.state.selectedBootId = moved.id;
            });
            persistBootOrder(prevEntries);
          } else {
            card.style.transition = 'transform 180ms cubic-bezier(0.2, 0.85, 0.25, 1)';
            card.style.transform = '';
            rows.forEach((row, i) => {
              if (i !== startIdx) {
                const inner = row.querySelector('[data-boot-id]');
                if (inner) inner.style.transform = '';
              }
            });
          }
        };

        const onCancel = (ev) => {
          if (ev.pointerId !== e.pointerId) return;
          detachPointerListeners();
          if (!dragging) return;

          card.classList.remove('is-dragging');
          card.style.transition = '';
          card.style.transform = '';
          rows.forEach((row, i) => {
            if (i === startIdx) return;
            const inner = row.querySelector('[data-boot-id]');
            if (inner) {
              inner.style.transition = '';
              inner.style.transform = '';
            }
          });
        };

        window.addEventListener('pointermove', onMove);
        window.addEventListener('pointerup', onUp);
        window.addEventListener('pointercancel', onCancel);
      });
    });
  }

  const { renderConsoleTab } = createVmSettingsConsole({ appCtx });

  // 电源 (VmPowerService)
  function renderPowerTab(host) {
    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isNotOff = !appCtx.isVmPoweredOff(vm);
    const isNotOffOrRunning = !appCtx.isVmPoweredOffOrRunning(vm);
    const adv = appCtx.state.advSettings;

    const hibUnavailable = isLive && (!vmDetail || vmDetail.enableHibernation === null || vmDetail.enableHibernation === undefined);
    const hibReason = hibUnavailable
      ? t('当前无法读取此设置')
      : isNotOff
        ? t('需要先关闭虚拟机')
        : '';

    const turnOffUnavailable = isLive && (!vmDetail || vmDetail.turnOffOnGuestRestart === null || vmDetail.turnOffOnGuestRestart === undefined);
    const turnOffReason = turnOffUnavailable
      ? t('当前无法读取此设置')
      : isNotOffOrRunning
        ? t('虚拟机处于关机或运行状态时才能修改此项')
        : '';

    const batteryAvailField = vmDetail?.battery ? (vmDetail.battery.Available ?? vmDetail.battery.available) : undefined;
    const batteryUnsupported = isLive && vmDetail?.battery != null && batteryAvailField === false;
    const batteryUnavailable = isLive && (!vmDetail || vmDetail.battery == null);
    const batteryReason = batteryUnsupported
      ? t('当前虚拟机不支持电池透传')
      : batteryUnavailable
        ? t('当前无法读取此设置')
        : isNotOff
          ? t('需要先关闭虚拟机')
          : '';

    const cardsHtml = renderSchemaToggleCardsHtml('vm.advanced.power', {
      t,
      renderSettingLabelHtml: appCtx.renderSettingLabelHtml,
      resolveItem(item) {
        if (item.id === 'hibernation') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !hibUnavailable,
            canModify: !(hibUnavailable || isNotOff),
            reason: hibReason
          }));
          return {
            checked: !hibUnavailable && adv.hibernation,
            cond,
            fallbackReason: hibReason
          };
        }
        if (item.id === 'turnOffOnRestart') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !turnOffUnavailable,
            canModify: !(turnOffUnavailable || isNotOffOrRunning),
            reason: turnOffReason
          }));
          return {
            checked: !turnOffUnavailable && adv.turnOffOnRestart,
            cond,
            fallbackReason: turnOffReason
          };
        }
        if (item.id === 'batteryPassthrough') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !batteryUnsupported && !batteryUnavailable,
            canModify: !(batteryUnsupported || batteryUnavailable || isNotOff),
            isHardUnsupported: batteryUnsupported,
            reason: batteryReason
          }));
          return {
            checked: !batteryUnavailable && !batteryUnsupported && adv.batteryPassthrough,
            cond,
            fallbackReason: batteryReason
          };
        }
        return {};
      }
    });

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="isa-grid-2x2">
          ${cardsHtml}
        </div>
      </div>
    `;
  }

  // 高级 -> 安全 (安全启动、状态与迁移加密、受防护模式，全部来自 VmSecurityService)
  function renderSecurityTab(host) {
    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const isRunning = !appCtx.isVmPoweredOff(vm);
    const secUnavailable = isLive && !vmDetail?.sec;
    const secSaving = Boolean(vm?.id && appCtx.state._secSavingByVm?.[vm.id]);
    const adv = appCtx.state.advSettings;
    const localCanEditShield = !isGen1 && !isRunning && !secUnavailable;
    const localCanEditEnc = localCanEditShield && !adv.shielding;
    const shieldCond = getVmFieldCondition(vm, vmDetail, 'Security.Shielding', () => ({
      available: !secUnavailable,
      canModify: localCanEditShield,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持受防护模式') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : ''
    }));
    const encCond = getVmFieldCondition(vm, vmDetail, 'Security.Encryption', () => ({
      available: !secUnavailable,
      canModify: localCanEditEnc,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持状态与迁移加密') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : adv.shielding ? t('已由受防护模式锁定开启') : ''
    }));
    const sbCond = getVmFieldCondition(vm, vmDetail, 'Security.SecureBoot', () => ({
      available: !secUnavailable,
      canModify: localCanEditEnc,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持安全启动') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : adv.shielding ? t('已由受防护模式锁定，需先关闭受防护模式才能更改') : ''
    }));
    const sbTplCond = getVmFieldCondition(vm, vmDetail, 'Security.SecureBootTemplate', () => ({
      available: !secUnavailable,
      canModify: localCanEditEnc,
      isHardUnsupported: isGen1,
      reason: isGen1 ? t('仅第 2 代虚拟机支持安全启动') : secUnavailable ? t('当前无法读取安全设置') : isRunning ? t('需要先关闭虚拟机') : adv.shielding ? t('已由受防护模式锁定，需先关闭受防护模式才能更改') : ''
    }));
    const canEditShield = shieldCond.canModify && !secSaving;
    const canEditEnc = encCond.canModify && !secSaving;
    const detailTpls = vmDetail?.secureBootTemplates ?? null;
    const hostTpls = appCtx.serverAdapter.isLive
      ? (Array.isArray(detailTpls) ? detailTpls : Array.isArray(appCtx.serverAdapter.state.secureBootTemplates) ? appCtx.serverAdapter.state.secureBootTemplates : null)
      : null;
    const noHostTemplates = appCtx.serverAdapter.isLive && Array.isArray(hostTpls) && hostTpls.length === 0;
    const sbBaseLocked = !sbCond.canModify || noHostTemplates || secSaving;
    const sbTemplateLocked = Boolean(adv.secureBoot) && !sbTplCond.canModify;
    const encOn = !isGen1 && Boolean(adv.encryptState);
    const shieldOn = !isGen1 && Boolean(adv.shielding);

    const mapTplDisplay = (rawName, rawId) => {
      const lower = String(rawName || '').toLowerCase();
      const idLower = String(rawId || '').toLowerCase().replace(/[{}]/g, '');
      if (idLower === '1734c6e8-3154-4dda-ba5f-a874cc483422' || lower.includes('microsoft windows') || lower === 'microsoftwindows') {
        return { value: 'Microsoft Windows', label: 'Windows' };
      }
      if (idLower === '272e7447-90a4-4563-a4b9-8e4ab00526ce' || lower.includes('uefi')) {
        return { value: tk('Microsoft UEFI 证书颁发机构'), label: 'UEFI / CA' };
      }
      if (idLower === '4292ae2b-ee2c-42b5-a969-dd8f8689f6f3' || lower.includes('shielded') || lower.includes('open source') || lower.includes('开源')) {
        return { value: tk('受防护的开源 VM'), label: t('受防护的开源 VM') };
      }
      const val = rawId || rawName;
      return { value: val, label: rawName || rawId };
    };
    const sbChoices = [{ value: 'off', label: t('关闭') }];
    if (Array.isArray(hostTpls) && hostTpls.length > 0) {
      hostTpls.forEach((tpl) => {
        const tid = String(tpl?.Id ?? tpl?.id ?? '').trim();
        const tname = String(tpl?.Name ?? tpl?.name ?? tid).trim();
        const mapped = mapTplDisplay(tname, tid);
        if (mapped.value && !sbChoices.some((c) => c.value === mapped.value)) {
          sbChoices.push({ value: mapped.value, label: mapped.label });
        }
      });
    } else if (!noHostTemplates) {
      sbChoices.push(
        { value: 'Microsoft Windows', label: 'Windows' },
        { value: tk('Microsoft UEFI 证书颁发机构'), label: 'UEFI / CA' },
        { value: tk('受防护的开源 VM'), label: t('受防护的开源 VM') }
      );
    }
    const rawCurTplId = String(adv.secureBootTemplateId || '').trim();
    const curTplClean = rawCurTplId.toLowerCase().replace(/[{}]/g, '');
    const isUnknownCustomGuid = Boolean(
      !isGen1 && adv.secureBoot && curTplClean && !(curTplClean in appCtx.KNOWN_SB_TEMPLATES) && !sbChoices.some((c) => c.value === adv.secureBootTemplate || c.value.toLowerCase().replace(/[{}]/g, '') === curTplClean)
    );
    if (isUnknownCustomGuid) {
      sbChoices.push({ value: rawCurTplId, label: rawCurTplId.toUpperCase() });
    }
    const sbValue = !isGen1 && adv.secureBoot ? (isUnknownCustomGuid ? rawCurTplId : adv.secureBootTemplate) : 'off';
    const sbColsCls = sbChoices.length >= 4 ? 'cols-4' : sbChoices.length === 3 ? 'cols-3' : '';
    const sbPillsHtml = sbChoices
      .map((c) => {
        const optDisabled = sbBaseLocked || (c.value !== 'off' && sbTemplateLocked);
        return `<button type="button" class="isa-pill-btn${sbValue === c.value ? ' active' : ''}" data-security-sb-val="${appCtx.escapeHtmlText(c.value)}" ${optDisabled ? 'disabled' : ''}>${appCtx.escapeHtmlText(c.label)}</button>`;
      })
      .join('');

    const sbDesc = t('决定开机时允许启动哪些系统：Windows 选 Windows，Linux 或第三方签名系统选 UEFI / CA，PE、macOS 或未签名系统选关闭');
    const sbReason = isGen1
      ? t('仅第 2 代虚拟机支持安全启动')
      : secUnavailable
        ? t('当前无法读取安全设置')
        : isRunning
          ? t('需要先关闭虚拟机')
          : adv.shielding
            ? t('已由受防护模式锁定，需先关闭受防护模式才能更改')
            : '';
    const sbBlockingCondition = !sbCond.canModify ? sbCond : sbTemplateLocked ? sbTplCond : null;
    const sbDisabledReason = sbBlockingCondition
      ? sbBlockingCondition.reason || sbReason
      : noHostTemplates ? t('宿主机未提供可用的安全启动模板') : '';
    const encDesc = t('加密保存状态、快照内存文件以及跨宿主机实时迁移数据，开启时会自动启用 vTPM 并签发宿主机密钥');
    const encReason = isGen1
      ? t('仅第 2 代虚拟机支持状态与迁移加密')
      : secUnavailable
        ? t('当前无法读取安全设置')
        : isRunning
          ? t('需要先关闭虚拟机')
          : adv.shielding
            ? t('已由受防护模式锁定开启')
            : '';
    const shieldDesc = t('企业级隔离模式，会强制锁定安全启动、vTPM 与状态加密，并禁用控制台画面与增强会话，仅能通过 RDP 或 SSH 远程连接，个人单机通常无需开启');
    const shieldReason = isGen1
      ? t('仅第 2 代虚拟机支持受防护模式')
      : secUnavailable
        ? t('当前无法读取安全设置')
        : isRunning
          ? t('需要先关闭虚拟机')
          : '';
    const secReasonTone = isGen1 ? 'hard' : 'action';

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="settings-section-title${sbBaseLocked ? ' is-disabled' : ''}" style="margin-top:0;">
          ${appCtx.renderSettingLabelHtml(t('安全启动'), sbDesc, sbDisabledReason, sbBlockingCondition?.isHardUnsupported ? 'hard' : secReasonTone)}
        </div>
        <div class="isa-pill-track ${sbColsCls}${sbBaseLocked ? ' is-disabled' : ''}">
          ${sbPillsHtml}
        </div>
        <div class="isa-grid-2x2" style="margin-top:14px;">
          <div class="isa-card uniform-1row${canEditEnc ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('状态与迁移加密'), encDesc, !encCond.canModify ? ((encCond.source === 'server' && encCond.reason) ? encCond.reason : (encCond.reason || encReason)) : '', encCond.isHardUnsupported ? 'hard' : secReasonTone)}
              <div class="winui-switch ${encOn ? 'on' : ''}${canEditEnc ? '' : ' disabled is-locked'}" data-security-key="encryptState" data-custom-switch="true"${canEditEnc ? '' : ' aria-disabled="true"'}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
          <div class="isa-card uniform-1row${canEditShield ? '' : ' is-disabled'}">
            <div class="isa-card-row">
              ${appCtx.renderSettingLabelHtml(t('受防护模式'), shieldDesc, !shieldCond.canModify ? ((shieldCond.source === 'server' && shieldCond.reason) ? shieldCond.reason : (shieldCond.reason || shieldReason)) : '', shieldCond.isHardUnsupported ? 'hard' : secReasonTone)}
              <div class="winui-switch ${shieldOn ? 'on' : ''}${canEditShield ? '' : ' disabled is-locked'}" data-security-key="shielding" data-custom-switch="true"${canEditShield ? '' : ' aria-disabled="true"'}><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
            </div>
          </div>
        </div>
      </div>
    `;

    const isStillOnSecurityTab = (targetVmId) =>
      (!targetVmId || appCtx.getVm()?.id === targetVmId) &&
      appCtx.state.navTarget === 'vm' &&
      appCtx.state.activeTabKey === 'advanced' &&
      appCtx.state.advancedSubKey === 'security';

    host.querySelectorAll('[data-security-sb-val]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (btn.disabled) return;
        const targetVmId = vm && !vm._empty ? vm.id : '';
        const savingMap = (appCtx.state._secSavingByVm ||= {});
        if (targetVmId && savingMap[targetVmId]) return;
        const val = btn.getAttribute('data-security-sb-val');
        const vmAdvEntry = targetVmId ? appCtx.state.advSettingsByVm?.[targetVmId] : null;
        const prevSb = vmAdvEntry ? vmAdvEntry.secureBoot : appCtx.state.advSettings.secureBoot;
        const prevTpl = vmAdvEntry ? vmAdvEntry.secureBootTemplate : appCtx.state.advSettings.secureBootTemplate;
        const applySbValues = (sbVal, tplVal) => {
          if (targetVmId && appCtx.state.advSettingsByVm?.[targetVmId]) {
            appCtx.state.advSettingsByVm[targetVmId].secureBoot = sbVal;
            appCtx.state.advSettingsByVm[targetVmId].secureBootTemplate = tplVal;
          }
          if (!targetVmId || appCtx.getVm()?.id === targetVmId) {
            appCtx.state.advSettings.secureBoot = sbVal;
            appCtx.state.advSettings.secureBootTemplate = tplVal;
          }
        };
        const nextSb = val !== 'off';
        const nextTpl = val === 'off' ? prevTpl : val;
        applySbValues(nextSb, nextTpl);
        if (appCtx.serverAdapter.isLive && targetVmId) {
          savingMap[targetVmId] = true;
          const endSbWrite = appCtx.beginVmWrite?.(targetVmId, 'secureBoot');
          const endTplWrite = appCtx.beginVmWrite?.(targetVmId, 'secureBootTemplate');
          renderSecurityTab(host);
          appCtx.bindSettingsHostControls(host);
          try {
            let enabledSbInThisCall = false;
            if (val === 'off') {
              await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBoot', false);
            } else {
              if (!prevSb) {
                await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBoot', true);
                enabledSbInThisCall = true;
              }
              try {
                await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBootTemplate', val);
              } catch (tplErr) {
                if (enabledSbInThisCall) {
                  await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'secureBoot', false).catch(() => {});
                }
                throw tplErr;
              }
            }
            appCtx.showNotice(t('已应用'));
          } catch (err) {
            applySbValues(prevSb, prevTpl);
            appCtx.showNotice(err, 'error', { fallback: t('保存安全启动设置失败') });
          } finally {
            delete savingMap[targetVmId];
            endSbWrite?.();
            endTplWrite?.();
            if (isStillOnSecurityTab(targetVmId)) {
              renderSecurityTab(host);
              appCtx.bindSettingsHostControls(host);
            }
          }
          return;
        }
        renderSecurityTab(host);
        appCtx.bindSettingsHostControls(host);
        appCtx.showNotice(t('已应用'));
      });
    });

    host.querySelectorAll('[data-security-key]').forEach((sw) => {
      sw.addEventListener('click', async () => {
        if (appCtx.isControlDisabled?.(sw)) return;
        const targetVmId = vm && !vm._empty ? vm.id : '';
        const savingMap = (appCtx.state._secSavingByVm ||= {});
        if (targetVmId && savingMap[targetVmId]) return;
        const key = sw.dataset.securityKey;
        if (key === 'encryptState') {
          if (!canEditEnc) return;
          const next = !adv.encryptState;
          if (appCtx.serverAdapter.isLive && targetVmId) {
            savingMap[targetVmId] = true;
            const endWrite = appCtx.beginVmWrite?.(targetVmId, 'encryptState');
            renderSecurityTab(host);
            appCtx.bindSettingsHostControls(host);
            try {
              await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'encryptState', next);
              appCtx.showNotice(t('已应用'));
            } catch (err) {
              appCtx.showNotice(err, 'error', { fallback: t('保存加密设置失败') });
            } finally {
              delete savingMap[targetVmId];
              endWrite?.();
              if (isStillOnSecurityTab(targetVmId)) {
                renderSecurityTab(host);
                appCtx.bindSettingsHostControls(host);
              }
            }
            return;
          }
          adv.encryptState = next;
          if (adv.encryptState) {
            adv.tpmEnabled = true;
            const mod = appCtx.devicesMod || (await appCtx.loadDevicesMod());
            mod.ensureVtpmHostKeyForVm(appCtx.state, vm, INITIAL_VTPM_BY_VM);
          }
        } else if (key === 'shielding') {
          if (!canEditShield) return;
          const next = !adv.shielding;
          if (appCtx.serverAdapter.isLive && targetVmId) {
            savingMap[targetVmId] = true;
            const endWrite = appCtx.beginVmWrite?.(targetVmId, 'shielding');
            renderSecurityTab(host);
            appCtx.bindSettingsHostControls(host);
            try {
              await appCtx.serverAdapter.saveSecuritySetting(targetVmId, 'shielding', next);
              appCtx.showNotice(t('已应用'));
            } catch (err) {
              appCtx.showNotice(err, 'error', { fallback: t('保存受防护模式设置失败') });
            } finally {
              delete savingMap[targetVmId];
              endWrite?.();
              if (isStillOnSecurityTab(targetVmId)) {
                renderSecurityTab(host);
                appCtx.bindSettingsHostControls(host);
              }
            }
            return;
          }
          adv.shielding = next;
          if (adv.shielding) {
            adv.secureBoot = true;
            adv.tpmEnabled = true;
            const mod = appCtx.devicesMod || (await appCtx.loadDevicesMod());
            mod.ensureVtpmHostKeyForVm(appCtx.state, vm, INITIAL_VTPM_BY_VM);
            adv.encryptState = true;
            adv.consoleSupport = false;
          }
        }
        if (isStillOnSecurityTab(targetVmId)) {
          renderSecurityTab(host);
          appCtx.bindSettingsHostControls(host);
          appCtx.showNotice(t('已应用'));
        }
      });
    });
  }

  // 高级 -> 其他 (PCIe 设备引导 + 完整 SCSI 命令集 + 开机数字小键盘)
  function renderCompatTab(host) {
    const vm = appCtx.getVm();
    const isLive = Boolean(appCtx.serverAdapter?.isLive);
    const vmDetail = vm?.id ? (appCtx.getVmDetail?.(vm.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[vm.id] ?? null) : null;
    const isGen1 = vm?.generation === 1 || vm?.gen === 1;
    const isRunning = !appCtx.isVmPoweredOff(vm);
    const compatSaving = Boolean(vm?.id && appCtx.state._compatSavingByVm?.[vm.id]);
    const adv = appCtx.state.advSettings;
    const pcieCfg = ((appCtx.state.pcieSettingsByVm ??= {})[vm.id] ??= { emulationEnabled: true, topology: '0', bootVpci: false, bootVpciAvailable: true });
    const rawBootAvail = vmDetail?.pcie ? (vmDetail.pcie.BootPciExpressAvailable ?? vmDetail.pcie.bootPciExpressAvailable) : undefined;
    const bootVpciUnavailable = isLive && !vmDetail?.pcie;
    const bootVpciUnsupported = isLive && vmDetail?.pcie != null && rawBootAvail === false;
    const bootVpciOn = !isGen1 && !bootVpciUnavailable && !bootVpciUnsupported && Boolean(pcieCfg.bootVpci);
    const bootVpciReason = isGen1
      ? t('仅第 2 代虚拟机支持通过 UEFI 加载 vPCI 驱动引导')
      : bootVpciUnsupported
        ? t('当前宿主机或虚拟机版本不支持 PCIe 设备引导')
        : bootVpciUnavailable
          ? t('当前无法读取此设置')
          : isRunning
            ? t('需要先关闭虚拟机')
            : '';

    const fullScsiUnavailable = isLive && (!vmDetail || vmDetail.allowFullScsiCommandSet === null || vmDetail.allowFullScsiCommandSet === undefined);
    const fullScsiOn = !fullScsiUnavailable && Boolean(adv.fullScsi);
    const hasSecurityData = !isLive || Boolean((vmDetail?.sec || vmDetail?.vtpm) && adv.vbsOptOut !== null && adv.vbsOptOut !== undefined);
    const isShielded = !isGen1 && Boolean(adv.shielding);
    const vbsOptOutOn = adv.vbsOptOut === true;
    const fullScsiSecMissing = !isGen1 && !fullScsiOn && !hasSecurityData;
    const fullScsiBlockedByPolicy = !isGen1 && !fullScsiOn && (isShielded || !vbsOptOutOn);
    const fullScsiReason = fullScsiUnavailable
      ? t('当前无法读取此设置')
      : fullScsiSecMissing
        ? t('当前无法读取安全与 VBS 状态，暂不可启用')
        : (!isGen1 && !fullScsiOn && isShielded)
          ? t('已在“高级 → 安全”开启受防护模式，需先关闭受防护模式并前往“设备 → vTPM”开启“禁用 VBS”')
          : (!isGen1 && !fullScsiOn && !vbsOptOutOn)
            ? (isRunning
                ? t('需先关闭虚拟机，再前往“设备 → vTPM”开启“禁用 VBS”后才能启用')
                : t('需先前往“设备 → vTPM”开启“禁用 VBS”后才能启用'))
            : isRunning
              ? t('需要先关闭虚拟机')
              : '';

    const numLockUnavailable = isLive && (!vmDetail || vmDetail.numLock === null || vmDetail.numLock === undefined);
    const numLockReason = numLockUnavailable
      ? t('当前无法读取此设置')
      : isRunning
        ? t('需要先关闭虚拟机')
        : '';

    let canEditPcieBoot = false;
    let canEditFullScsi = false;

    const cardsHtml = renderSchemaToggleCardsHtml('vm.advanced.other', {
      t,
      renderSettingLabelHtml: appCtx.renderSettingLabelHtml,
      resolveItem(item) {
        if (item.id === 'bootPciExpress') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !bootVpciUnavailable && !bootVpciUnsupported,
            canModify: !isGen1 && !isRunning && !bootVpciUnavailable && !bootVpciUnsupported,
            isHardUnsupported: isGen1 || bootVpciUnsupported,
            reason: bootVpciReason
          }));
          canEditPcieBoot = cond.canModify && !compatSaving;
          return {
            checked: bootVpciOn,
            cond,
            busy: compatSaving,
            locked: !canEditPcieBoot,
            fallbackReason: bootVpciReason,
            customAttrHtml: 'data-custom-switch="true"'
          };
        }
        if (item.id === 'fullScsi') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !fullScsiUnavailable,
            canModify: !fullScsiUnavailable && !isRunning && !fullScsiSecMissing && !fullScsiBlockedByPolicy,
            reason: fullScsiReason
          }));
          canEditFullScsi = cond.canModify && !compatSaving;
          return {
            checked: fullScsiOn,
            cond,
            busy: compatSaving,
            locked: !canEditFullScsi,
            fallbackReason: fullScsiReason,
            customAttrHtml: 'data-custom-switch="true"'
          };
        }
        if (item.id === 'numLock') {
          const cond = resolveSchemaFieldCondition(vm, vmDetail, item, () => ({
            available: !numLockUnavailable,
            canModify: !(numLockUnavailable || isRunning),
            reason: numLockReason
          }));
          return {
            checked: !numLockUnavailable && adv.numLock,
            cond,
            fallbackReason: numLockReason
          };
        }
        return {};
      }
    });

    host.innerHTML = `
      <div style="padding:4px 0 24px 0;">
        <div class="isa-grid-2x2">
          ${cardsHtml}
        </div>
      </div>
    `;

    host.querySelectorAll('[data-compat-key]').forEach((sw) => {
      sw.addEventListener('click', () => {
        if (appCtx.isControlDisabled?.(sw)) return;
        const targetVmId = vm && !vm._empty ? vm.id : '';
        const savingMap = (appCtx.state._compatSavingByVm ||= {});
        if (targetVmId && savingMap[targetVmId]) return;
        const key = sw.dataset.compatKey;
        let nextVal = false;
        let prevVal = false;
        if (key === 'bootVpci') {
          if (!canEditPcieBoot) return;
          prevVal = Boolean(pcieCfg.bootVpci);
          nextVal = !prevVal;
          pcieCfg.bootVpci = nextVal;
        } else if (key === 'fullScsi') {
          if (!canEditFullScsi) return;
          prevVal = Boolean(adv.fullScsi);
          nextVal = !prevVal;
          adv.fullScsi = nextVal;
          if (targetVmId && appCtx.state.advSettingsByVm?.[targetVmId]) {
            appCtx.state.advSettingsByVm[targetVmId].fullScsi = nextVal;
          }
        } else {
          return;
        }
        const isStillOnCompatTab = () =>
          (!targetVmId || appCtx.getVm()?.id === targetVmId) &&
          appCtx.state.navTarget === 'vm' &&
          appCtx.state.activeTabKey === 'advanced' &&
          appCtx.state.advancedSubKey === 'compat';
        if (appCtx.serverAdapter.isLive && targetVmId) {
          savingMap[targetVmId] = true;
          const endWrite = appCtx.beginVmWrite?.(targetVmId, key === 'fullScsi' ? 'fullScsi' : null);
          renderCompatTab(host);
          appCtx.bindSettingsHostControls(host);
          Promise.resolve()
            .then(() => appCtx.serverAdapter.saveCompatSetting(targetVmId, key, nextVal))
            .then(() => appCtx.showNotice(t('已应用')))
            .catch((err) => {
              if (key === 'bootVpci') {
                if (appCtx.state.pcieSettingsByVm?.[targetVmId]) {
                  appCtx.state.pcieSettingsByVm[targetVmId].bootVpci = prevVal;
                }
                pcieCfg.bootVpci = prevVal;
              } else if (key === 'fullScsi') {
                if (appCtx.state.advSettingsByVm?.[targetVmId]) {
                  appCtx.state.advSettingsByVm[targetVmId].fullScsi = prevVal;
                }
                if (appCtx.getVm()?.id === targetVmId) {
                  appCtx.state.advSettings.fullScsi = prevVal;
                }
              }
              appCtx.showNotice(err, 'error', { fallback: t('保存兼容设置失败') });
            })
            .finally(() => {
              delete savingMap[targetVmId];
              endWrite?.();
              if (isStillOnCompatTab()) {
                renderCompatTab(host);
                appCtx.bindSettingsHostControls(host);
              }
            });
          return;
        }
        renderCompatTab(host);
        appCtx.bindSettingsHostControls(host);
        appCtx.showNotice(t('已应用'));
      });
    });
  }

  Object.assign(appCtx, {
    renderBootTab,
    renderCompatTab,
    renderConsoleTab,
    renderMemorySection,
    renderPowerTab,
    renderSecurityTab
  });
}
