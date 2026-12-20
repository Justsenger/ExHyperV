import { t, tf } from '../i18n.js';
import { isVmPoweredOff } from '../vm-state.js';
import { escapeDeviceHtml, fitAttachedDevices, renderDeviceStepIconHtml, withFreshVmContext } from './shared.js';

// ============================================================================
// PCIe Workbench (对齐存储物理磁盘直通交互：单机列表 + 全局 PCIe 设备池选择)
// ============================================================================
function resolvePcieClassIconSpec(classType = '', name = '') {
  const t = String(classType).trim().toUpperCase();
  const n = String(name).toUpperCase();
  if (t === 'DISPLAY') return { glyph: '&#xF211;', fluent: false };
  if (t === 'COMPUTEACCELERATOR') return { glyph: '&#xEEA1;', fluent: false };
  if (t === 'NET' || t === 'NETCLIENT') return { glyph: '&#xE839;', fluent: false };
  if (t === 'MODEM') return { glyph: '&#xE701;', fluent: false };
  if (t === 'BLUETOOTH') return { glyph: '&#xE702;', fluent: false };
  if (t === 'USB' || t === 'USBDEVICE') return { glyph: n.includes('USB4') ? '&#xE945;' : '&#xECF0;', fluent: false };
  if (t === 'DISKDRIVE') return { glyph: '&#xEDA2;', fluent: false };
  if (t === 'SCSIADAPTER' || t === 'HDC') return { glyph: '&#xEC59;', fluent: false };
  if (t === 'MEDIA' || t === 'SOUND' || t === 'AUDIOENDPOINT') return { glyph: '&#xE995;', fluent: false };
  if (t === 'CAMERA' || t === 'IMAGE') return { glyph: '&#xE714;', fluent: false };
  if (t === 'HIDCLASS' || t === 'KEYBOARD' || t === 'MOUSE') return { glyph: '&#xE928;', fluent: false };
  if (t === 'PORTS' || t === 'MULTIPORTSERIAL') return { glyph: '&#xF6A3;', fluent: true };
  if (t === 'SENSOR') return { glyph: '&#xE957;', fluent: false };
  if (t === 'SECURITYDEVICES') return { glyph: '&#xE83D;', fluent: false };
  if (t === 'SMARTCARDREADER') return { glyph: '&#xE8C7;', fluent: false };
  return { glyph: '&#xF0F5;', fluent: true };
}

function renderPcieClassIconHtml(classType = '', name = '', extraClass = '', style = '') {
  const spec = resolvePcieClassIconSpec(classType, name);
  const cls = `fi${spec.fluent ? ' fi-fluent' : ''}${extraClass ? ` ${extraClass}` : ''}`;
  return `<span class="${cls}"${style ? ` style="${style}"` : ''}>${spec.glyph}</span>`;
}

function resolvePcieClassGlyph(classType = '', name = '') {
  return resolvePcieClassIconSpec(classType, name).glyph;
}

function resolvePcieClassLabel(classType = '') {
  const raw = String(classType).trim();
  const classUpper = raw.toUpperCase();
  if (!raw) return '--';
  if (classUpper === 'DISPLAY') return t('显示适配器');
  if (classUpper === 'COMPUTEACCELERATOR') return t('计算加速器');
  if (classUpper === 'NET' || classUpper === 'NETCLIENT') return t('网络适配器');
  if (classUpper === 'MODEM') return t('调制解调器');
  if (classUpper === 'BLUETOOTH') return t('蓝牙设备');
  if (classUpper === 'USB' || classUpper === 'USBDEVICE') return t('USB 控制器');
  if (classUpper === 'DISKDRIVE') return t('磁盘驱动器');
  if (classUpper === 'SCSIADAPTER' || classUpper === 'HDC') return t('存储控制器');
  if (classUpper === 'MEDIA' || classUpper === 'SOUND' || classUpper === 'AUDIOENDPOINT') return t('音视频设备');
  if (classUpper === 'CAMERA' || classUpper === 'IMAGE') return t('摄像头');
  if (classUpper === 'HIDCLASS' || classUpper === 'KEYBOARD' || classUpper === 'MOUSE') return t('输入设备');
  if (classUpper === 'PORTS') return t('端口设备');
  if (classUpper === 'MULTIPORTSERIAL') return t('多口串口控制器');
  if (classUpper === 'MULTIFUNCTION') return t('多功能设备');
  if (classUpper === 'SENSOR') return t('传感器');
  if (classUpper === 'SECURITYDEVICES') return t('安全设备');
  if (classUpper === 'SMARTCARDREADER') return t('智能卡读卡器');
  if (classUpper === 'SYSTEM') return t('系统设备');
  return raw;
}

function resolvePcieShortClassLabel(classType = '', name = '') {
  const raw = String(classType).trim();
  const classUpper = raw.toUpperCase();
  if (!raw) return '';
  if (classUpper === 'DISPLAY') return t('显示');
  if (classUpper === 'COMPUTEACCELERATOR') return t('算力');
  if (classUpper === 'NET' || classUpper === 'NETCLIENT') return t('网络');
  if (classUpper === 'MODEM') return t('调制解调器');
  if (classUpper === 'BLUETOOTH') return t('蓝牙');
  if (classUpper === 'USB' || classUpper === 'USBDEVICE') return 'USB';
  if (classUpper === 'DISKDRIVE') return t('磁盘');
  if (classUpper === 'SCSIADAPTER' || classUpper === 'HDC') return t('存储');
  if (classUpper === 'SOUND' || classUpper === 'AUDIOENDPOINT' || (classUpper === 'MEDIA' && /audio|音频/i.test(name))) return t('音频');
  if (classUpper === 'MEDIA') return t('音视频');
  if (classUpper === 'CAMERA' || classUpper === 'IMAGE') return t('摄像头');
  if (classUpper === 'HIDCLASS' || classUpper === 'KEYBOARD' || classUpper === 'MOUSE') return t('输入');
  if (classUpper === 'PORTS') return t('端口');
  if (classUpper === 'MULTIPORTSERIAL') return t('串口');
  if (classUpper === 'MULTIFUNCTION') return t('多功能');
  if (classUpper === 'SENSOR') return t('传感器');
  if (classUpper === 'SECURITYDEVICES') return t('安全');
  if (classUpper === 'SMARTCARDREADER') return t('智能卡');
  if (classUpper === 'SYSTEM') return t('系统');
  return raw;
}

function renderPcieIncludedDevicesKvHtml(includedDevices = []) {
  const rawList = Array.isArray(includedDevices) ? includedDevices : [];
  const grouped = [];
  const indexByKey = new Map();
  for (const item of rawList) {
    if (!item) continue;
    const name = String(item.name || '').trim();
    if (!name) continue;
    const cls = String(item.classType || '').trim();
    const key = `${cls.toLowerCase()}\0${name.toLowerCase()}`;
    const existingIdx = indexByKey.get(key);
    if (existingIdx !== undefined) {
      grouped[existingIdx].count += 1;
    } else {
      indexByKey.set(key, grouped.length);
      grouped.push({ name, cls, count: 1 });
    }
  }
  if (grouped.length === 0) return '';
  const rows = grouped
    .map((item) => {
      const displayName = item.count > 1 ? `${item.name} × ${item.count}` : item.name;
      const tag = resolvePcieShortClassLabel(item.cls, item.name);
      const badgeHtml = tag ? `<span class="pcie-subdev-badge">${escapeDeviceHtml(tag)}</span>` : '';
      return `
        <div class="pcie-subdev-row">
          <div class="pcie-subdev-main">
            ${renderPcieClassIconHtml(item.cls, item.name, 'pcie-subdev-icon')}
            <span class="pcie-subdev-name" title="${escapeDeviceHtml(displayName)}">${escapeDeviceHtml(displayName)}</span>
          </div>
          ${badgeHtml}
        </div>
      `;
    })
    .join('');
  return `
    <div class="dt-kv-item is-wide">
      <div class="dt-kv-head">
        <div class="dt-kv-title">${t('包含设备')}</div>
      </div>
      <div class="pcie-subdev-list">${rows}</div>
    </div>
  `;
}

export function renderPcieWorkbench(host, ctx) {
  const {
    state,
    vm,
    vmItems = [],
    HOST_PCIE_DEVICES = [],
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    showNotice,
    onLayoutNeeded,
    bindHostControls,
    setPageTabsTrailingAction
  } = ctx;

  if (ctx.isLive) {
    state.hostPcieDevices = Array.isArray(HOST_PCIE_DEVICES) ? HOST_PCIE_DEVICES.map((d) => ({ ...d })) : [];
    const prevExp = new Map(((state.pcieDevicesByVm || {})[vm.id] || []).map((x) => [x.id, x.manualExpanded]));
    state.pcieDevicesByVm ||= {};
    state.pcieDevicesByVm[vm.id] = (Array.isArray(ctx.livePcieDevices) ? ctx.livePcieDevices : []).map((d) => ({
      ...d,
      manualExpanded: prevExp.get(d.id)
    }));
  } else if (!Array.isArray(state.hostPcieDevices)) {
    state.hostPcieDevices = JSON.parse(JSON.stringify(HOST_PCIE_DEVICES));
  }
  if (!state.pciePoolExpandedIds || typeof state.pciePoolExpandedIds !== 'object') {
    state.pciePoolExpandedIds = {};
  }
  if (!state.pcieDevicesByVm) state.pcieDevicesByVm = {};
  if (!Array.isArray(state.pcieDevicesByVm[vm.id])) state.pcieDevicesByVm[vm.id] = [];
  if (!state.pcieSettingsByVm) state.pcieSettingsByVm = {};
  if (!state.pcieSettingsByVm[vm.id]) {
    state.pcieSettingsByVm[vm.id] = { emulationEnabled: true, topology: '0', bootVpci: false };
  }

  const hostPool = state.hostPcieDevices;
  const devices = state.pcieDevicesByVm[vm.id];
  const notPoweredOff = !isVmPoweredOff(vm);
  const running = notPoweredOff;
  const mode = state.pcieMode === 'settings' ? 'list' : (state.pcieMode || 'list');

  setPageTabsTrailingAction?.('', null);

  const rerender = () => {
    renderPcieWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  const clearPcieTimer = () => {
    if (state.pcieTaskTimer) {
      clearTimeout(state.pcieTaskTimer);
      state.pcieTaskTimer = null;
    }
  };

  const assignDeviceToTarget = (hd, targetKind, targetVmId = '') => {
    if (hd.ownerKind === 'vm' && hd.ownerVmId && Array.isArray(state.pcieDevicesByVm[hd.ownerVmId])) {
      state.pcieDevicesByVm[hd.ownerVmId] = state.pcieDevicesByVm[hd.ownerVmId].filter(
        (x) => !(x.path && hd.path && x.path.toLowerCase() === hd.path.toLowerCase())
      );
    }
    if (targetKind === 'host') {
      hd.ownerKind = 'host';
      hd.ownerVmId = '';
      hd.ownerVmName = '';
      return;
    }
    const targetVm = vmItems.find((v) => v.id === targetVmId) || vm;
    hd.ownerKind = 'vm';
    hd.ownerVmId = targetVm.id;
    hd.ownerVmName = targetVm.name;
    if (!Array.isArray(state.pcieDevicesByVm[targetVm.id])) state.pcieDevicesByVm[targetVm.id] = [];
    state.pcieDevicesByVm[targetVm.id].push({
      id: `pcie-${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
      hostId: hd.id,
      name: hd.name,
      classType: hd.classType,
      glyph: hd.glyph || '\uF0F5',
      guestMode: '0',
      instanceId: hd.instanceId,
      path: hd.path,
      vendor: hd.vendor,
      includedDevices: Array.isArray(hd.includedDevices) ? hd.includedDevices.map((item) => ({ ...item })) : [],
      expanded: false
    });
  };

  const attachCompanionDevicesToVm = (parentHd, targetVmId) => {
    if (!Array.isArray(parentHd?.companions) || parentHd.companions.length === 0) return [];
    if (!Array.isArray(state.pcieDevicesByVm[targetVmId])) state.pcieDevicesByVm[targetVmId] = [];
    const addedNames = [];
    parentHd.companions.forEach((comp) => {
      const compPathLower = String(comp.path || '').toLowerCase();
      if (!compPathLower) return;
      Object.keys(state.pcieDevicesByVm).forEach((vid) => {
        if (vid === targetVmId || !Array.isArray(state.pcieDevicesByVm[vid])) return;
        state.pcieDevicesByVm[vid] = state.pcieDevicesByVm[vid].filter(
          (x) => String(x.path || '').toLowerCase() !== compPathLower
        );
      });
      const alreadyInTarget = state.pcieDevicesByVm[targetVmId].some(
        (x) => String(x.path || '').toLowerCase() === compPathLower
      );
      if (alreadyInTarget) return;
      state.pcieDevicesByVm[targetVmId].push({
        id: `pcie-${Date.now()}-${Math.random().toString(36).slice(2, 6)}`,
        hostId: comp.id,
        name: comp.name,
        classType: comp.classType || 'MEDIA',
        glyph: comp.glyph || '\uE995',
        guestMode: '0',
        instanceId: comp.instanceId,
        path: comp.path,
        vendor: comp.vendor || parentHd.vendor,
        expanded: false
      });
      addedNames.push(comp.name);
    });
    return addedNames;
  };

  const schedulePcieQueueExecution = () => {
    clearPcieTimer();
    state.pcieTaskTimer = setTimeout(() => {
      const curP = state.pcieProgress;
      if (!curP || state.pcieMode !== 'progress') return;

      const succeeded = [];
      const failures = [];
      curP.queueIds.forEach((id) => {
        const hd = hostPool.find((x) => x.id === id);
        if (!hd) return;
        const failReason = t(String(hd.passthroughError || '').trim());
        if (failReason) {
          failures.push({ name: hd.name, reason: failReason });
          return;
        }
        assignDeviceToTarget(hd, 'vm', vm.id);
        succeeded.push(hd.name);
        if (curP.approveCompanions) {
          succeeded.push(...attachCompanionDevicesToVm(hd, vm.id));
        }
      });

      curP.succeededNames = succeeded;
      curP.failures = failures;
      curP.failed = failures.length > 0 && succeeded.length === 0;
      curP.partialFailed = failures.length > 0 && succeeded.length > 0;
      curP.activeIdx = curP.failed ? 3 : curP.steps.length;
      curP.done = true;
      if (failures.length === 0) {
        clearPcieTimer();
        state.pcieProgress = null;
        state.pcieSelectedHostIds = [];
        state.pcieMode = 'list';
        rerender();
        showNotice?.(tf('已为“{0}”添加 {1} 个 PCIe 设备', vm.name, succeeded.length));
        return;
      }
      rerender();

      if (failures.length > 0) {
        const header =
          succeeded.length > 0
            ? tf('已为 {0} 分配 {1} 个设备，{2} 个设备直通失败', vm.name, succeeded.length, failures.length)
            : tf('{0} 直通失败', failures.length === 1 ? failures[0].name : tf('{0} 个设备', failures.length));
        const details = failures.map((f) => tf('{0}：{1}', f.name, f.reason));
        const noticeText =
          failures.length === 1 && succeeded.length === 0
            ? tf('{0} 直通失败：{1}', failures[0].name, failures[0].reason)
            : `${header}\n${details.join('\n')}`;
        showNotice?.(noticeText, 'error');
      }
    }, 600);
  };

  const normalizePcieStep = (rawStep) => {
    const s = String(rawStep ?? '').trim();
    const map = {
      '0': 'Ready',
      Ready: 'Ready',
      '1': 'ConfirmLastGpu',
      ConfirmLastGpu: 'ConfirmLastGpu',
      '2': 'ConfirmOfflineDisks',
      ConfirmOfflineDisks: 'ConfirmOfflineDisks',
      '3': 'ConfirmCompanions',
      ConfirmCompanions: 'ConfirmCompanions',
      '4': 'Completed',
      Completed: 'Completed',
      '5': 'Cancelled',
      Cancelled: 'Cancelled',
      '6': 'Failed',
      Failed: 'Failed',
      '7': 'ConfirmMmio',
      ConfirmMmio: 'ConfirmMmio',
      '8': 'ConfirmInputDevices',
      ConfirmInputDevices: 'ConfirmInputDevices'
    };
    return map[s] || s;
  };

  const extractPcieCardKey = (pciePath) => {
    const s = String(pciePath || '').trim();
    return /#PCI\([0-9a-f]{4}\)$/i.test(s) ? s.slice(0, -3).toLowerCase() : '';
  };

  const findLivePcieCompanions = (hd, poolList, stateMessage) => {
    const out = [];
    const seen = new Set();
    const selfInst = String(hd?.instanceId || '').toLowerCase();
    const selfPath = String(hd?.path || '').toLowerCase();
    const cardKey = extractPcieCardKey(hd?.path);
    const selfOwnerKey = `${hd?.ownerKind || ''}:${hd?.ownerVmId || ''}`;
    if (cardKey && Array.isArray(poolList)) {
      for (const cand of poolList) {
        if (!cand) continue;
        const cInst = String(cand.instanceId || '').toLowerCase();
        const cPath = String(cand.path || '').toLowerCase();
        if ((selfInst && cInst === selfInst) || (selfPath && cPath === selfPath)) continue;
        const cOwnerKey = `${cand.ownerKind || ''}:${cand.ownerVmId || ''}`;
        if (cOwnerKey !== selfOwnerKey) continue;
        if (extractPcieCardKey(cand.path) === cardKey) {
          const dedup = cInst || cPath || String(cand.name || '');
          if (dedup && !seen.has(dedup)) {
            seen.add(dedup);
            out.push({ name: cand.name || t('PCIe 设备'), classType: cand.classType || '', path: cand.path || '', instanceId: cand.instanceId || '' });
          }
        }
      }
    }
    if (out.length === 0 && stateMessage) {
      const lines = String(stateMessage).split(/\r?\n/).map((l) => l.trim()).filter((l) => l.startsWith('• '));
      for (const line of lines) {
        const nm = line.slice(2).trim();
        if (nm && !seen.has(nm.toLowerCase())) {
          seen.add(nm.toLowerCase());
          const matched = (poolList || []).find((c) => String(c?.name || '').trim().toLowerCase() === nm.toLowerCase());
          out.push({ name: nm, classType: matched?.classType || '', path: matched?.path || '', instanceId: matched?.instanceId || '' });
        }
      }
    }
    return out;
  };

  const runLivePcieSessionQueue = async (selectedHostObjs) => {
    clearPcieTimer();
    const isLivePcie = Boolean(ctx.isLive && ctx.serverAdapter);
    if (!isLivePcie) return false;
    state.pcieMode = 'progress';
    state.pcieProgress = {
      steps: [t('检查 MMIO'), t('关闭虚拟机'), t('参数调整'), t('添加设备')],
      activeIdx: 0,
      done: false,
      failed: false,
      partialFailed: false,
      powerSkipped: false,
      mmioApproved: false,
      succeededNames: [],
      skippedNames: [],
      failures: [],
      decision: null,
      decisionTitle: '',
      decisionMessage: '',
      decisionRequestId: null,
      companions: [],
      liveQueue: [...selectedHostObjs],
      liveSession: null,
      liveState: null
    };
    rerender();

    const advanceLoop = async () => {
      const p = state.pcieProgress;
      if (!p || state.pcieMode !== 'progress') return;
      while (p.liveQueue.length > 0 && state.pcieMode === 'progress') {
        const hd = p.liveQueue[0];
        try {
          if (!p.liveSession) {
            p.liveSession = await ctx.serverAdapter.createPcieAssignmentSession({
              device: hd,
              allDevices: hostPool,
              targetKind: 'vm',
              targetVmId: vm.id,
              targetVmName: vm.name
            });
          }
          const pendingAnswer = p.nextDecision || null;
          p.nextDecision = null;
          const st = await p.liveSession.advance(pendingAnswer);
          p.liveState = st;
          const stepName = normalizePcieStep(st?.step ?? st?.Step ?? '');
          const isDecision =
            Boolean(st?.requiresDecision ?? st?.RequiresDecision) ||
            stepName === 'ConfirmMmio' ||
            stepName === 'ConfirmLastGpu' ||
            stepName === 'ConfirmOfflineDisks' ||
            stepName === 'ConfirmInputDevices' ||
            stepName === 'ConfirmCompanions';
          if (isDecision) {
            p.decisionTitle = String(st?.title ?? st?.Title ?? '').trim();
            p.decisionMessage = String(st?.message ?? st?.Message ?? t('需要确认后继续')).trim();
            p.decisionRequestId = st?.requestId ?? st?.RequestId ?? null;
            if (stepName === 'ConfirmMmio') {
              p.activeIdx = notPoweredOff ? 1 : 2;
              p.decision = 'ConfirmMmio';
              p.companions = [];
            } else if (stepName === 'ConfirmLastGpu') {
              if (!p.mmioApproved && notPoweredOff) p.powerSkipped = true;
              p.activeIdx = 3;
              p.decision = 'ConfirmLastGpu';
              p.companions = [];
            } else if (stepName === 'ConfirmOfflineDisks') {
              if (!p.mmioApproved && notPoweredOff) p.powerSkipped = true;
              p.activeIdx = 3;
              p.decision = 'ConfirmOfflineDisks';
              p.companions = [];
            } else if (stepName === 'ConfirmInputDevices') {
              if (!p.mmioApproved && notPoweredOff) p.powerSkipped = true;
              p.activeIdx = 3;
              p.decision = 'ConfirmInputDevices';
              p.companions = [];
            } else if (stepName === 'ConfirmCompanions') {
              if (!p.mmioApproved && notPoweredOff) p.powerSkipped = true;
              p.activeIdx = 3;
              p.decision = 'ConfirmCompanions';
              p.companions = findLivePcieCompanions(hd, hostPool, p.decisionMessage);
            } else {
              p.activeIdx = 3;
              p.decision = 'ConfirmMessage';
              p.companions = [];
            }
            rerender();
            return;
          }
          if (!p.mmioApproved && notPoweredOff) p.powerSkipped = true;
          p.activeIdx = 3;
          await p.liveSession.release().catch(() => {});
          p.liveSession = null;
          p.liveQueue.shift();
          if (stepName === 'Completed') {
            p.succeededNames.push(hd.name);
          } else if (stepName === 'Cancelled') {
            p.skippedNames.push(hd.name);
          } else {
            p.failures.push({ name: hd.name, reason: String(st?.message ?? st?.Message ?? t('分配失败')) });
          }
        } catch (err) {
          if (p.liveSession) {
            await p.liveSession.release().catch(() => {});
            p.liveSession = null;
          }
          p.liveQueue.shift();
          p.failures.push({ name: hd.name, reason: err?.message || t('分配失败') });
        }
      }
      const hasFailure = p.failures.length > 0;
      const skippedCount = p.skippedNames.length;
      p.activeIdx = 3;
      p.failed = hasFailure && p.succeededNames.length === 0;
      p.partialFailed = hasFailure && p.succeededNames.length > 0;
      p.done = true;
      await ctx.refreshVm?.(vm.id);
      if (!hasFailure && skippedCount === 0) {
        state.pcieProgress = null;
        state.pcieSelectedHostIds = [];
        state.pcieMode = 'list';
        rerender();
        showNotice?.(t('已应用'));
      } else {
        rerender();
        if (hasFailure) {
          showNotice?.(
            p.failures
              .map((f) =>
                String(f.reason || '').toLowerCase().startsWith(String(f.name || '').toLowerCase())
                  ? f.reason
                  : tf('{0}：{1}', f.name, f.reason)
              )
              .join('\n'),
            'error'
          );
        }
      }
    };
    state.pcieProgress.resumeLive = advanceLoop;
    void advanceLoop();
    return true;
  };

  const startPcieAssignFlow = (selectedHostObjs) => {
    if (ctx.isLive && ctx.serverAdapter) {
      void runLivePcieSessionQueue(selectedHostObjs);
      return;
    }
    clearPcieTimer();
    const queueIds = selectedHostObjs.map((x) => x.id);
    const companionItems = [];
    const seenCompanionPaths = new Set(devices.map((d) => String(d.path || '').toLowerCase()).filter(Boolean));
    selectedHostObjs.forEach((hd) => {
      if (!Array.isArray(hd.companions)) return;
      hd.companions.forEach((comp) => {
        const key = String(comp.path || comp.name || '').toLowerCase();
        if (!key || seenCompanionPaths.has(key)) return;
        seenCompanionPaths.add(key);
        companionItems.push({ ...comp, sourceName: hd.name });
      });
    });

    const needsStaticConfig = !state.pcieMmioExpandedByVm?.[vm.id];

    state.pcieMode = 'progress';
    state.pcieProgress = {
      steps: [t('检查 MMIO'), t('关闭虚拟机'), t('参数调整'), t('添加设备')],
      activeIdx: 0,
      done: false,
      failed: false,
      partialFailed: false,
      succeededNames: [],
      failures: [],
      decision: null, // 'PowerOff' | 'ConfirmCompanions'
      powerChecked: false,
      powerSkipped: false,
      needsStaticConfig,
      mmioChecked: false,
      safetyChecked: false,
      queueIds,
      companions: companionItems,
      companionPrompted: false,
      approveCompanions: false
    };
    rerender();

    const stepTick = () => {
      const p = state.pcieProgress;
      if (!p || state.pcieMode !== 'progress' || p.decision || p.done || p.failed) return;

      if (p.activeIdx === 1 && !p.powerChecked) {
        p.powerChecked = true;
        if (notPoweredOff) {
          if (p.needsStaticConfig) {
            p.decision = 'PowerOff';
            rerender();
            return;
          }
          p.powerSkipped = true;
        }
      }

      if (p.activeIdx === 2 && !p.mmioChecked) {
        p.mmioChecked = true;
        if (!state.pcieMmioExpandedByVm) state.pcieMmioExpandedByVm = {};
        state.pcieMmioExpandedByVm[vm.id] = true;
      }

      if (p.activeIdx === 3 && !p.safetyChecked) {
        p.safetyChecked = true;
        if (!p.companionPrompted && p.companions.length > 0) {
          p.companionPrompted = true;
          p.decision = 'ConfirmCompanions';
          rerender();
          return;
        }
      }

      if (p.activeIdx === 3) {
        rerender();
        schedulePcieQueueExecution();
        return;
      }

      p.activeIdx += 1;
      rerender();
      state.pcieTaskTimer = setTimeout(stepTick, 450);
    };

    state.pcieTaskTimer = setTimeout(stepTick, 450);
  };

  // =========================================================================
  // View 3: PCIe 分配进度与交互确认视图（对齐 GPU 驱动部署 .dev-task-list）
  // =========================================================================
  if (mode === 'progress' && state.pcieProgress) {
    const p = state.pcieProgress;

    let inlineActionsStepIdx = -1;
    let inlineActionsHtml = '';
    let decisionBoxHtml = '';

    if (p.decision === 'PowerOff') {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="pcieFlowCancelBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="pcieFlowPowerOffBtn" type="button">${t('关机并继续')}</button>`,
        null
      );
    } else if (p.decision === 'ConfirmMmio') {
      decisionBoxHtml = `
        <div class="dev-inline-decision" style="padding:12px 16px;">
          ${p.decisionTitle ? `<div style="font-size:13px;font-weight:600;color:var(--TextFillColorPrimaryBrush);margin-bottom:4px;">${escapeDeviceHtml(p.decisionTitle)}</div>` : ''}
          <div style="font-size:13px;color:var(--TextFillColorPrimaryBrush);line-height:1.5;white-space:pre-wrap;">${escapeDeviceHtml(p.decisionMessage || '')}</div>
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="pcieFlowGpuOnlyBtn" type="button">${t('跳过')}</button><button class="winui-btn accent" id="pcieFlowContinueBtn" type="button">${notPoweredOff ? t('关机并继续') : t('确定')}</button>`,
        null
      );
    } else if (p.decision === 'ConfirmLastGpu' || p.decision === 'ConfirmOfflineDisks' || p.decision === 'ConfirmInputDevices' || p.decision === 'ConfirmMessage') {
      decisionBoxHtml = `
        <div class="dev-inline-decision" style="padding:12px 16px;">
          ${p.decisionTitle ? `<div style="font-size:13px;font-weight:600;color:var(--TextFillColorPrimaryBrush);margin-bottom:4px;">${escapeDeviceHtml(p.decisionTitle)}</div>` : ''}
          <div style="font-size:13px;color:var(--TextFillColorPrimaryBrush);line-height:1.5;white-space:pre-wrap;">${escapeDeviceHtml(p.decisionMessage || '')}</div>
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="pcieFlowGpuOnlyBtn" type="button">${t('跳过')}</button><button class="winui-btn accent" id="pcieFlowContinueBtn" type="button">${t('确定')}</button>`,
        null
      );
    } else if (p.decision === 'ConfirmCompanions') {
      const companionList = Array.isArray(p.companions) ? p.companions : [];
      const companionRowsHtml = companionList.length > 0
        ? companionList
            .map(
              (comp) => `
                <div class="dev-task-row" style="padding:8px 12px;column-gap:12px;">
                  <div class="tc-head-icon-box pcie-companion-icon" style="width:38px;height:38px;font-size:17px;flex-shrink:0;">${renderPcieClassIconHtml(comp.classType, comp.name, '', 'font-size:17px;color:var(--TextFillColorPrimaryBrush);')}</div>
                  <div style="min-width:0;">
                    <div style="font-size:15px;font-weight:400;color:var(--TextFillColorPrimaryBrush);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;" title="${escapeDeviceHtml(comp.name)}">${escapeDeviceHtml(comp.name)}</div>
                  </div>
                  <span class="dev-picker-tag">${t('关联设备')}</span>
                </div>
              `
            )
            .join('')
        : `<div style="font-size:13px;color:var(--TextFillColorPrimaryBrush);line-height:1.5;white-space:pre-wrap;">${escapeDeviceHtml(p.decisionMessage || '')}</div>`;
      decisionBoxHtml = `
        <div class="dev-inline-decision" style="padding:12px 16px;">
          <div style="font-size:13px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${tf('检测到关联设备，是否一并分配给 {0}？', escapeDeviceHtml(vm.name))}</div>
          <div class="dev-picker-list">${companionRowsHtml}</div>
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="pcieFlowGpuOnlyBtn" type="button">${t('跳过')}</button><button class="winui-btn accent" id="pcieFlowContinueBtn" type="button">${t('确定')}</button>`,
        null
      );
    } else {
      ctx.setPageTabsTrailingAction?.('', null);
    }

    const skippedCount = Array.isArray(p.skippedNames) ? p.skippedNames.length : 0;
    const rowsHtml = p.steps
      .map((label, idx) => {
        const isLastStep = idx === p.steps.length - 1;
        const failedStep = isLastStep && p.failed;
        const partialStep = isLastStep && p.partialFailed;
        const hasStepError = failedStep || partialStep;
        const isSkipped = (idx === 1 && (p.powerSkipped || !notPoweredOff) && p.activeIdx > 1) || (idx === 2 && !(p.needsStaticConfig || p.mmioApproved) && p.activeIdx > 2);
        const done = !isSkipped && !hasStepError && ((p.done && idx <= p.activeIdx) || idx < p.activeIdx);
        const active = !p.done && idx === p.activeIdx;
        const iconHtml = renderDeviceStepIconHtml({ skipped: isSkipped, done, failed: hasStepError, active });
        const rowRightHtml =
          active && idx === inlineActionsStepIdx
            ? inlineActionsHtml
            : partialStep
              ? `<span class="dev-status-muted">${tf('部分失败（已分配 {0} 个）', p.succeededNames.length)}</span>`
              : failedStep
                ? `<span class="dev-status-muted">${t('直通失败')}</span>`
                : isLastStep && p.done && !hasStepError && skippedCount > 0
                  ? `<span class="dev-status-muted">${tf('已分配 {0} 个，已跳过 {1} 个', p.succeededNames.length, skippedCount)}</span>`
                  : '';
        const inlineHtml = active && decisionBoxHtml ? decisionBoxHtml : '';
        return `
          <div class="dev-task-row ${active ? 'is-active' : done ? 'is-done' : 'is-pending'}">
            <div class="dev-task-icon">${iconHtml}</div>
            <div style="font-size:14.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);min-width:0;">${escapeDeviceHtml(label)}</div>
            ${rowRightHtml}
          </div>
          ${inlineHtml}
        `;
      })
      .join('');

    if (!p.decision) {
      if (p.done) {
        ctx.setPageTabsTrailingAction?.(
          `<button class="winui-btn" id="pcieFlowDoneBtn" type="button">${t('返回')}</button>`,
          null
        );
      } else {
        ctx.setPageTabsTrailingAction?.(
          `<button class="winui-btn" id="pcieFlowCancelBtn" type="button" disabled>${t('返回')}</button>`,
          null
        );
      }
    }
    host.innerHTML = `
      <div class="dev-stack">
        <div class="dev-task-list">${rowsHtml}</div>
      </div>
    `;

    const advanceAfterDecision = (explicitApprove = null) => {
      if (ctx.isLive && p.resumeLive && p.decisionRequestId) {
        const curDecision = p.decision;
        const approve = explicitApprove !== null
          ? Boolean(explicitApprove)
          : curDecision === 'ConfirmCompanions'
            ? Boolean(p.approveCompanions)
            : true;
        if (curDecision === 'ConfirmMmio' && approve) {
          p.mmioApproved = true;
          p.activeIdx = 2;
        }
        p.decision = null;
        p.nextDecision = { requestId: p.decisionRequestId, approve };
        p.decisionRequestId = null;
        rerender();
        void p.resumeLive();
        return;
      }
      p.decision = null;
      if (p.activeIdx === 1) {
        vm.running = false;
        vm.state = 'PoweredOff';
        vm.stateRaw = 'PoweredOff';
        p.activeIdx = 2;
        rerender();
        state.pcieTaskTimer = setTimeout(() => {
          const curP = state.pcieProgress;
          if (!curP || state.pcieMode !== 'progress') return;
          curP.mmioChecked = true;
          curP.activeIdx = 3;
          advanceAfterDecision();
        }, 450);
        return;
      }

      if (!p.companionPrompted && p.companions.length > 0) {
        p.safetyChecked = true;
        p.companionPrompted = true;
        p.decision = 'ConfirmCompanions';
        rerender();
        return;
      }

      rerender();
      schedulePcieQueueExecution();
    };

    (document.getElementById('pcieFlowPowerOffBtn') || host.querySelector('#pcieFlowPowerOffBtn'))?.addEventListener('click', () => {
      advanceAfterDecision();
    });

    (document.getElementById('pcieFlowGpuOnlyBtn') || host.querySelector('#pcieFlowGpuOnlyBtn'))?.addEventListener('click', () => {
      p.approveCompanions = false;
      advanceAfterDecision(false);
    });

    (document.getElementById('pcieFlowContinueBtn') || host.querySelector('#pcieFlowContinueBtn'))?.addEventListener('click', () => {
      if (p.decision === 'ConfirmCompanions') {
        p.approveCompanions = true;
      }
      advanceAfterDecision(true);
    });

    const exitProgress = async (toMode = 'list') => {
      clearPcieTimer();
      if (p.liveSession) {
        await p.liveSession.release().catch(() => {});
      }
      state.pcieProgress = null;
      state.pcieSelectedHostIds = [];
      state.pcieMode = toMode;
      rerender();
    };

    (document.getElementById('pcieFlowCancelBtn') || host.querySelector('#pcieFlowCancelBtn'))?.addEventListener('click', () => exitProgress('add'));
    (document.getElementById('pcieFlowDoneBtn') || host.querySelector('#pcieFlowDoneBtn'))?.addEventListener('click', () => exitProgress('list'));

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 2: 从宿主机 PCIe 设备池分配（完全对齐存储「物理磁盘」选择器）
  // =========================================================================
  if (mode === 'add') {
    const isOtherVmRunning = (hd) => {
      if (hd.ownerKind !== 'vm' || !hd.ownerVmId || hd.ownerVmId === vm.id) return false;
      const other = vmItems.find((v) => v.id === hd.ownerVmId);
      if (other) return !isVmPoweredOff(other);
      if (hd.ownerVmState) return !isVmPoweredOff({ state: hd.ownerVmState });
      return true;
    };

    if (!Array.isArray(state.pcieSelectedHostIds)) state.pcieSelectedHostIds = [];

    const isAttachedToCurVm = (hd) =>
      (hd.ownerKind === 'vm' && hd.ownerVmId === vm.id) ||
      devices.some(
        (d) =>
          (d.hostId && d.hostId === hd.id) ||
          (d.path && hd.path && d.path.toLowerCase() === hd.path.toLowerCase())
      );

    const canSelectHostDevice = (hd) => {
      if (hd.canPassthrough === false) return false;
      if (isAttachedToCurVm(hd)) return false;
      return true;
    };

    const validSelectedSet = new Set(
      state.pcieSelectedHostIds.filter((id) => {
        const hd = hostPool.find((x) => x.id === id);
        return hd && canSelectHostDevice(hd);
      })
    );
    state.pcieSelectedHostIds = [...validSelectedSet];

    const sortedHostPool = [...hostPool].sort((a, b) => {
      const aCan = canSelectHostDevice(a) ? 0 : 1;
      const bCan = canSelectHostDevice(b) ? 0 : 1;
      if (aCan !== bCan) return aCan - bCan;
      return String(a.name || '').localeCompare(String(b.name || ''), 'en', {
        sensitivity: 'base',
        numeric: true
      });
    });

    const poolCardsHtml = sortedHostPool
      .map((hd) => {
        const expanded = Object.prototype.hasOwnProperty.call(state.pciePoolExpandedIds, hd.id)
          ? state.pciePoolExpandedIds[hd.id] === true
          : hd.poolExpanded === true;
        const attachedHere = isAttachedToCurVm(hd);
        const otherRunning = isOtherVmRunning(hd);
        const selectable = canSelectHostDevice(hd);
        const sel = selectable && validSelectedSet.has(hd.id);

        let tagHtml = '';
        if (attachedHere) {
          tagHtml = `<span class="dev-picker-tag">${t('使用中')}</span>`;
        } else if (hd.canPassthrough === false) {
          const reasonText = t(hd.unavailabilityReason) || t('当前不可作为直通设备');
          tagHtml = `<span class="dev-picker-tag-wrap" data-stop-prop><span class="dev-picker-tag">${t('不可直通')}</span><button class="setting-info-btn" style="width:22px;height:22px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:14px;">&#xE946;</span></button></span>`;
        } else if (hd.ownerKind === 'vm') {
          const vmName = hd.ownerVmName || hd.ownerVmId;
          const transferText = tf('由 {0} 使用，选中后可转移到当前虚拟机', vmName);
          tagHtml = `<span class="dev-picker-tag-wrap" data-stop-prop><span class="dev-picker-tag">${t('其他虚拟机使用中')}</span><button class="setting-info-btn" style="width:22px;height:22px;padding:0;" data-info-desc="${escapeDeviceHtml(transferText)}" title="${escapeDeviceHtml(transferText)}" type="button"><span class="fi" style="font-size:14px;">&#xE946;</span></button></span>`;
        } else {
          const quirkText = hd.resetQuirk === 'AmdResetBug'
            ? t('此显卡存在已知硬件复位缺陷，虚拟机重启后可能掉线或报错，通常需重启宿主机恢复。')
            : hd.resetQuirk === 'BrokenReset'
              ? t('此设备存在已知硬件复位缺陷，虚拟机重启后可能掉线，需彻底关机或重启宿主机恢复。')
              : '';
          tagHtml = quirkText
            ? `<span class="dev-picker-tag-wrap" data-stop-prop><span class="dev-picker-tag">${t('可分配')}</span><button class="setting-info-btn" style="width:22px;height:22px;padding:0;" data-info-desc="${escapeDeviceHtml(quirkText)}" title="${escapeDeviceHtml(quirkText)}" type="button"><span class="fi" style="font-size:14px;">&#xE946;</span></button></span>`
            : `<span class="dev-picker-tag">${t('可分配')}</span>`;
        }

        const kvItems = expanded
          ? [
              renderTitleFirstKvItemHtml({ title: t('类别'), stateText: resolvePcieClassLabel(hd.classType || hd.displayClassType) }),
              renderTitleFirstKvItemHtml({ title: t('制造商'), stateText: hd.vendor || '--' }),
              renderPcieIncludedDevicesKvHtml(hd.includedDevices),
              renderTitleFirstKvItemHtml({ title: t('实例 ID'), stateText: hd.instanceId || '--', copyVal: hd.instanceId || '', wide: true }),
              renderTitleFirstKvItemHtml({ title: t('PCIe 路径'), stateText: hd.path || '--', copyVal: hd.path || '', wide: true })
            ].join('')
          : '';

        return `
          <div class="dev-b-card ${expanded ? 'is-expanded' : ''} ${sel ? 'is-selected' : ''} ${!selectable ? 'is-disabled' : ''}">
            <div class="dev-b-head" data-pcie-pool-toggle="${escapeDeviceHtml(hd.id)}" style="cursor:pointer;">
              <div class="${sel ? 'is-selected' : ''}" style="display:flex;align-items:center;gap:12px;flex-shrink:0;">
                <button type="button" class="dev-checkbox" data-stop-prop data-pcie-pick="${escapeDeviceHtml(hd.id)}" aria-label="${escapeDeviceHtml(hd.name)}" aria-pressed="${sel}" ${selectable ? '' : 'disabled'} style="padding:0;">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</button>
                <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;">
                  ${renderPcieClassIconHtml(hd.classType, hd.name)}
                </div>
              </div>
              <div class="dev-b-identity">
                <div class="dev-b-title" style="font-weight:400;">${escapeDeviceHtml(hd.name)}</div>
              </div>
              <div class="dev-b-actions">
                ${tagHtml}
                <button class="round-icon-btn" data-stop-prop data-pcie-pool-toggle="${escapeDeviceHtml(hd.id)}" type="button" title="${expanded ? t('收起详情') : t('展开详情')}" style="width:28px;height:28px;">
                  <span class="fi" style="font-size:12px;">${expanded ? '&#xE70E;' : '&#xE70D;'}</span>
                </button>
              </div>
            </div>
            ${expanded ? `<div class="dev-b-body"><div class="dt-kv-grid is-title-first is-2col">${kvItems}</div></div>` : ''}
          </div>
        `;
      })
      .join('');

    const selectedHostObjs = hostPool.filter((hd) => validSelectedSet.has(hd.id));

    setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="pcieAddBackBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="pcieAddConfirmBtn" type="button" ${selectedHostObjs.length === 0 ? 'disabled' : ''}>${t('添加')}</button>`,
      null
    );

    host.innerHTML = `
      <div class="dev-stack">
        ${
          sortedHostPool.length === 0
            ? `<div class="host-exp-muted" style="padding:12px 4px;">${t('未找到可用 PCIe 设备')}</div>`
            : `<div style="display:flex;flex-direction:column;gap:8px;">${poolCardsHtml}</div>`
        }
      </div>
    `;

    host.querySelectorAll('[data-stop-prop]').forEach((el) => {
      el.addEventListener('click', (e) => e.stopPropagation());
    });

    host.querySelectorAll('[data-pcie-pick]').forEach((el) => {
      el.addEventListener('click', (e) => {
        e.stopPropagation();
        const id = el.getAttribute('data-pcie-pick');
        if (!id) return;
        const cur = state.pcieSelectedHostIds;
        state.pcieSelectedHostIds = cur.includes(id) ? cur.filter((x) => x !== id) : [...cur, id];
        rerender();
      });
    });

    host.querySelectorAll('[data-pcie-pool-toggle]').forEach((el) => {
      el.addEventListener('click', (e) => {
        e.stopPropagation();
        const id = el.getAttribute('data-pcie-pool-toggle');
        const target = hostPool.find((x) => x.id === id);
        if (!target) return;
        const cur = Object.prototype.hasOwnProperty.call(state.pciePoolExpandedIds, id)
          ? state.pciePoolExpandedIds[id] === true
          : target.poolExpanded === true;
        const next = !cur;
        state.pciePoolExpandedIds[id] = next;
        target.poolExpanded = next;
        rerender();
      });
    });

    document.getElementById('pcieAddConfirmBtn')?.addEventListener('click', () => {
      if (selectedHostObjs.length === 0) return;
      startPcieAssignFlow(selectedHostObjs);
    });

    host.querySelectorAll('[data-pcie-pool-return]').forEach((btn) => {
      btn.addEventListener('click', async (e) => {
        e.stopPropagation();
        const id = btn.getAttribute('data-pcie-pool-return');
        const hd = hostPool.find((x) => x.id === id);
        if (!hd) return;
        if (ctx.isLive && ctx.serverAdapter) {
          let s = null;
          try {
            btn.disabled = true;
            s = await ctx.serverAdapter.createPcieAssignmentSession({
              device: hd,
              allDevices: hostPool,
              targetKind: 'host'
            });
            await s.advance(null);
            await ctx.refreshVm?.(vm.id);
            state.pcieSelectedHostIds = state.pcieSelectedHostIds.filter((x) => x !== id);
            rerender();
            showNotice?.(tf('已将“{0}”归还给宿主机', hd.name));
          } catch (err) {
            btn.disabled = false;
            showNotice?.(err?.message || tf('无法将“{0}”归还给宿主机', hd.name), 'error');
          } finally {
            if (s) await s.release().catch(() => {});
          }
          return;
        }
        assignDeviceToTarget(hd, 'host');
        state.pcieSelectedHostIds = state.pcieSelectedHostIds.filter((x) => x !== id);
        rerender();
      });
    });

    document.getElementById('pcieAddBackBtn')?.addEventListener('click', () => {
      state.pcieSelectedHostIds = [];
      state.pcieMode = 'list';
      rerender();
    });

    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: PCIe 列表主视图（.dev-b-card + .dev-add-card-row）
  // =========================================================================
  const addRowHtml = (isEmpty) => `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="pcieOpenAddBtn" type="button">
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">${t('添加 PCIe 设备')}</div>
        </div>
      </div>
    </button>
  `;

  const cardsHtml =
    devices.length === 0
      ? addRowHtml(true)
      : devices
          .map((d, idx) => {
            const disconnectLocked = !d.path && !d.instanceId;
            const kvItems = [
              renderTitleFirstKvItemHtml({ title: t('类别'), stateText: resolvePcieClassLabel(d.classType) }),
              renderTitleFirstKvItemHtml({ title: t('制造商'), stateText: d.vendor || '--' }),
              renderPcieIncludedDevicesKvHtml(d.includedDevices),
              renderTitleFirstKvItemHtml({ title: t('实例 ID'), stateText: d.instanceId || '--', copyVal: d.instanceId || '', wide: true }),
              renderTitleFirstKvItemHtml({ title: t('PCIe 路径'), stateText: d.path || '--', copyVal: d.path || '', wide: true })
            ].join('');

            return `
              <div class="dev-b-card">
                <div class="dev-b-head" data-pcie-toggle="${idx}">
                  <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;">
                    ${renderPcieClassIconHtml(d.classType, d.name)}
                  </div>
                  <div class="dev-b-identity">
                    <div class="dev-b-title" style="font-weight:400;">${escapeDeviceHtml(d.name)}</div>
                  </div>
                  <div class="dev-b-actions">
                    <div class="dev-b-actions-group" style="display:inline-flex;align-items:center;gap:6px;" data-stop-prop>
                      <button class="round-icon-btn" title="${t('断开直通并归还宿主机')}" data-pcie-remove="${idx}" ${disconnectLocked ? 'disabled' : ''} type="button">
                        <span class="fi fi-fluent" style="font-size:15px;">&#xF60A;</span>
                      </button>
                    </div>
                    <button class="dev-b-chevron" type="button"><span class="fi"></span></button>
                  </div>
                </div>
                <div class="dev-b-body"><div class="dt-kv-grid is-title-first is-2col">${kvItems}</div></div>
              </div>
            `;
          })
          .join('');

  host.innerHTML = `
    <div class="dev-stack">
      <div style="display:flex;flex-direction:column;gap:10px;">
        ${devices.length > 0 ? addRowHtml(false) : ''}
        ${cardsHtml}
      </div>
    </div>
  `;

  host.querySelector('#pcieOpenAddBtn')?.addEventListener('click', () => {
    state.pcieMode = 'add';
    state.pcieRemovingId = null;
    rerender();
  });

  fitAttachedDevices(host, Array.from(host.querySelectorAll('[data-pcie-toggle]'), (head, idx) => ({
    card: head.parentElement, head, details: head.nextElementSibling,
    chevron: head.querySelector('.dev-b-chevron'), toggleTitle: true,
    manual: devices[idx].manualExpanded,
    remember: open => { devices[idx].manualExpanded = open; }
  })));

  host.querySelectorAll('[data-pcie-remove]').forEach((btn) => {
    btn.addEventListener('click', async (e) => {
      e.stopPropagation();
      const idx = Number(btn.getAttribute('data-pcie-remove'));
      if (ctx.isLive && ctx.serverAdapter) {
        const removed = devices[idx];
        if (!removed) return;
        const matchedHost = hostPool.find(
          (hd) =>
            (removed.instanceId && hd.instanceId && hd.instanceId.toLowerCase() === removed.instanceId.toLowerCase()) ||
            (removed.path && hd.path && removed.path.toLowerCase() === hd.path.toLowerCase())
        );
        if (!matchedHost) {
          showNotice?.(t('在宿主机上找不到对应的 PCIe 设备'), 'error');
          return;
        }
        let s = null;
        try {
          btn.disabled = true;
          s = await ctx.serverAdapter.createPcieAssignmentSession({
            device: matchedHost,
            allDevices: hostPool,
            targetKind: 'host'
          });
          const detachRes = await s.advance(null);
          const detachStep = normalizePcieStep(detachRes?.step ?? detachRes?.Step ?? '');
          await ctx.refreshVm?.(vm.id);
          if (detachStep !== 'Completed') {
            btn.disabled = false;
            rerender();
            showNotice?.(String(detachRes?.message ?? detachRes?.Message ?? tf('无法将“{0}”归还给宿主机', removed.name)), 'error');
            return;
          }
          rerender();
          showNotice?.(t('已应用'));
        } catch (err) {
          btn.disabled = false;
          showNotice?.(err?.message || tf('无法将“{0}”归还给宿主机', removed.name), 'error');
        } finally {
          if (s) await s.release().catch(() => {});
        }
        return;
      }
      const removed = devices.splice(idx, 1)[0];
      if (!removed) return;
      const matchedHost = hostPool.find(
        (hd) =>
          (removed.hostId && hd.id === removed.hostId) ||
          (removed.path && hd.path && removed.path.toLowerCase() === hd.path.toLowerCase())
      );
      if (matchedHost) {
        matchedHost.ownerKind = 'host';
        matchedHost.ownerVmId = '';
        matchedHost.ownerVmName = '';
      }
      rerender();
      showNotice?.(tf('已断开“{0}”并归还给宿主机', removed.name));
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
