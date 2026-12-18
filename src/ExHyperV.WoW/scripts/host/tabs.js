import { t, tf } from '../i18n.js';
import { renderNpuNavigationIconSvg } from '../ui-design-data.js';
import {
  HOST_LED_OTHER_COLOR,
  HOST_SYS,
  HOST_TABS_BASE,
  SCHEDULER_OPTIONS,
  arrangeHostConsumers,
  buildActiveFocusSet,
  esc,
  getHostColor,
  getHostColorOrderMode,
  getHostGuestColor,
  getHostVmPaletteColor,
  getRunningLedVms,
  getSchedulerLabel,
  hostState,
  isMacPoolDefault,
  isMacPoolDirty,
  labelHtml,
  readNullableFloat,
  renderHostSegmentedBarHtml,
  resolveEffectiveServerProductSwitch,
  sanitizeEnvDiagnosticText
} from './state.js';
import { buildHostStorageBreakdown, renderHostStorageOverview } from './storage.js';
import {
  buildHostGpuBreakdown,
  buildHostMemoryBreakdown,
  getCpuCoreTypeMeta,
  getMockCpuHardwareProfile,
  parseHostSysCpuInfo,
  renderHostGpuOverview,
  renderHostMemoryOverview
} from './memory-gpu.js';
import { renderHostNetworkOverview } from './network-overview.js';

function renderResourceTab() {
  const sel = { kind: hostState.overviewResource || 'env' };
  let bodyHtml = '';

  if (sel.kind === 'env') {
    bodyHtml = renderEnvSectionHtml();
  } else if (sel.kind === 'cpu') {
      const liveReport = hostState.liveHostThreadReport;
      const liveThreads = Array.isArray(liveReport?.threads) ? liveReport.threads : null;
      const parsedSys = parseHostSysCpuInfo(HOST_SYS.cpu);
      const hostThreads = liveThreads && liveThreads.length > 0
        ? liveThreads.length
        : Math.max(1, Number(hostState.mockThreads) || HOST_SYS.threads || HOST_SYS.coreHistories.length || 12);
      const mockSocketCount = Math.max(1, Math.min(2, Number(hostState.mockSocketCount) || 1));
      const mockNumaCount = Math.max(mockSocketCount, Math.min(8, Number(hostState.mockNumaCount) || 1));

      const hostColor = getHostColor();
      const guestColor = getHostGuestColor();
      const colorOrder = getHostColorOrderMode();

      let runningVms;
      let lpRows;
      let summaryModelTitle = parsedSys.displayTitle;
      let socketBaseModel = parsedSys.baseModel;

      if (liveThreads && liveThreads.length > 0) {
        const resolveConsumerName = (c) => {
          const name = String(c?.name ?? '').trim();
          if (name) return name;
          const id = String(c?.vmId ?? '').trim();
          if (id && id !== '00000000-0000-0000-0000-000000000000') return id;
          return '';
        };
        const vmUsageTotals = new Map();
        liveThreads.forEach((snap) => {
          if (snap?.sample && snap.sample.isValid === false) return;
          (snap.consumers || []).forEach((c) => {
            if (c.isHost) return;
            const cName = resolveConsumerName(c);
            if (cName) {
              vmUsageTotals.set(cName, (vmUsageTotals.get(cName) || 0) + Math.max(0, Number(c.usagePercent) || 0));
            }
          });
        });
        const discoveredNames = Array.from(vmUsageTotals.keys()).sort(
          (a, b) => (vmUsageTotals.get(b) || 0) - (vmUsageTotals.get(a) || 0) || a.localeCompare(b)
        );
        const vmColorMap = new Map();
        discoveredNames.forEach((name, slotIdx) => {
          vmColorMap.set(name, {
            name,
            slotIdx,
            running: true,
            vcpu: 1,
            pct: vmUsageTotals.get(name) || 0,
            color: getHostVmPaletteColor(slotIdx)
          });
        });
        runningVms = Array.from(vmColorMap.values());
        const rawPkgList = liveThreads
          .map((snap) => snap.packageId ?? snap.socketIndex ?? null)
          .filter((v) => v !== null && v !== undefined && Number.isFinite(Number(v)))
          .map((v) => Number(v));
        const hasPkgIds = rawPkgList.length > 0;
        const pkgToIdx = new Map(
          Array.from(new Set(rawPkgList)).sort((a, b) => a - b).map((pkg, idx) => [pkg, idx])
        );
        const sortedLiveNumas = Array.from(
          new Set(liveThreads.map((snap) => Math.max(0, Number(snap.nodeNumber ?? snap.numaNode ?? 0) || 0)))
        ).sort((a, b) => a - b);
        const numaRankMap = new Map(sortedLiveNumas.map((n, i) => [n, i]));
        const fallbackSockets = parsedSys.socketCount;

        lpRows = liveThreads.map((snap, idx) => {
          const lp = typeof snap.logicalProcessorIndex === 'number' ? snap.logicalProcessorIndex : idx;
          const nodeIdx = Math.max(0, Number(snap.nodeNumber ?? snap.numaNode ?? 0) || 0);
          const rawPkg = snap.packageId ?? snap.socketIndex ?? null;
          const socketIdx = hasPkgIds && rawPkg !== null && pkgToIdx.has(Number(rawPkg))
            ? pkgToIdx.get(Number(rawPkg))
            : Math.min(fallbackSockets - 1, Math.floor(((numaRankMap.get(nodeIdx) || 0) * fallbackSockets) / Math.max(1, sortedLiveNumas.length)));
          const isSampleValid = !snap?.sample || snap.sample.isValid !== false;
          if (!isSampleValid) {
            const idleSlices = [{ vm: '__host__', label: t('宿主机'), pct: 0, color: hostColor }];
            return { lp, socketIdx, nodeIdx, totalPct: 0, vmUsed: 0, hostPct: 0, slices: idleSlices, dominant: idleSlices[0], coreMeta: getCpuCoreTypeMeta(lp, hostThreads, snap.coreType, null) };
          }
          const totalPct = Math.min(100, Math.max(0, Math.round(snap.totalUsagePercent || 0)));
          const rawHostPct = readNullableFloat(snap.hostUsagePercent);
          const rawUnattr = readNullableFloat(snap.unattributedUsagePercent);
          const hostPct = Math.round(rawHostPct ?? rawUnattr ?? 0);
          const hostSlice = (hostPct > 0 || (snap.consumers || []).length === 0)
            ? { vm: '__host__', label: t('宿主机'), pct: Math.max(0, hostPct), color: hostColor }
            : null;
          const vmSlices = [];
          let vmUsed = 0;
          (snap.consumers || []).forEach((c) => {
            if (c.isHost) return;
            const cName = resolveConsumerName(c);
            if (!cName) return;
            const p = Math.max(0, Math.round(c.usagePercent || 0));
            if (p <= 0) return;
            const meta = vmColorMap.get(cName);
            vmSlices.push({ vm: cName, label: cName, slotIdx: meta?.slotIdx ?? 0, pct: p, color: meta?.color || HOST_LED_OTHER_COLOR });
            vmUsed += p;
          });
          const unattrGuest = Math.round(snap.unattributedGuestUsagePercent || 0);
          const tailSlices = [];
          if (unattrGuest > 0) {
            tailSlices.push({ vm: '__guest__', label: t('虚拟机'), pct: unattrGuest, color: guestColor });
            vmUsed += unattrGuest;
          }
          if (rawHostPct !== null && rawUnattr !== null && rawUnattr > 0.5) {
            tailSlices.push({ vm: '__unattr__', __isOther: true, label: t('未归属'), pct: Math.max(1, Math.round(rawUnattr)), color: HOST_LED_OTHER_COLOR });
          }
          const slices = arrangeHostConsumers({
            hostItem: hostSlice,
            vmItems: vmSlices,
            tailItems: tailSlices,
            valueKey: 'pct',
            colorOrder
          });
          const dominant = slices.slice().sort((a, b) => b.pct - a.pct)[0] || { vm: '__host__', label: t('宿主机'), pct: totalPct, color: hostColor };
          return { lp, socketIdx, nodeIdx, totalPct, vmUsed, hostPct, slices, dominant, coreMeta: getCpuCoreTypeMeta(lp, hostThreads, snap.coreType, null) };
        });
        const actualSockCount = Math.max(1, new Set(lpRows.map((r) => r.socketIdx)).size);
        summaryModelTitle = actualSockCount > 1 && !/×|x\d+$/i.test(parsedSys.displayTitle)
          ? `${socketBaseModel} × ${actualSockCount}`
          : parsedSys.displayTitle;
      } else if (hostState.isLive) {
        const liveSockets = parsedSys.socketCount;
        const liveNumas = Math.max(liveSockets, Number(HOST_SYS.numaNodes) || 1);
        runningVms = [];
        lpRows = Array.from({ length: hostThreads }, (_, lp) => {
          const nodeIdx = Math.min(liveNumas - 1, Math.floor((lp * liveNumas) / Math.max(1, hostThreads)));
          const socketIdx = Math.min(liveSockets - 1, Math.floor((nodeIdx * liveSockets) / liveNumas));
          const hist = HOST_SYS.coreHistories[lp] || [0];
          const totalPct = Math.max(0, Math.min(100, Math.round(hist[hist.length - 1] ?? 0)));
          const slices = [{ vm: '__host__', label: t('宿主机'), pct: totalPct, color: hostColor }];
          return { lp, socketIdx, nodeIdx, totalPct, vmUsed: 0, hostPct: totalPct, slices, dominant: slices[0], coreMeta: getCpuCoreTypeMeta(lp, hostThreads, null, null) };
        });
      } else {
        const mockThreadCount = Math.max(mockNumaCount, hostThreads);
        const hwProfile = getMockCpuHardwareProfile(mockSocketCount, mockNumaCount, mockThreadCount);
        socketBaseModel = hwProfile.model;
        summaryModelTitle = mockSocketCount > 1 ? `${hwProfile.model} × ${mockSocketCount}` : hwProfile.model;
        runningVms = getRunningLedVms(mockThreadCount, mockNumaCount).map((vm, slotIdx) => ({ ...vm, slotIdx }));
        lpRows = Array.from({ length: mockThreadCount }, (_, lp) => {
          const nodeIdx = Math.min(mockNumaCount - 1, Math.floor((lp * mockNumaCount) / mockThreadCount));
          const socketIdx = Math.min(mockSocketCount - 1, Math.floor((nodeIdx * mockSocketCount) / mockNumaCount));
          const hist = HOST_SYS.coreHistories[lp] || HOST_SYS.coreHistories[lp % Math.max(1, HOST_SYS.coreHistories.length)] || [12];
          const eligibleVms = runningVms.filter((v) => !v.allowedLps || v.allowedLps.includes(lp));
          const vmBoost = Math.min(38, Math.max(0, eligibleVms.length - 2) * 4);
          const rawTotal = Math.max(6, Math.min(96, Math.round((hist[hist.length - 1] ?? 12) + ((lp * 5) % 14) + vmBoost)));
          const hostPct = Math.max(2, Math.min(18, Math.round(rawTotal * 0.16)));
          const vmBudget = Math.max(0, rawTotal - hostPct);
          const vmSlices = [];
          let vmUsed = 0;

          if (eligibleVms.length > 0 && vmBudget > 0) {
            const weights = eligibleVms.map((_, idx) => ((lp + idx * 2) % 4) + 1.5);
            const weightSum = weights.reduce((s, w) => s + w, 0) || 1;
            eligibleVms.forEach((vm, idx) => {
              if (vmUsed >= vmBudget) return;
              const remain = vmBudget - vmUsed;
              const rawShare = Math.round((vmBudget * weights[idx]) / weightSum);
              const share = idx === eligibleVms.length - 1
                ? remain
                : Math.min(remain, Math.max(1, rawShare));
              if (share > 0) {
                vmSlices.push({ vm: vm.name, label: vm.name, slotIdx: vm.slotIdx, pct: share, color: vm.color });
                vmUsed += share;
              }
            });
          }

          const finalHostPct = Math.max(2, rawTotal - vmUsed);
          const slices = arrangeHostConsumers({
            hostItem: { vm: '__host__', label: t('宿主机'), pct: finalHostPct, color: hostColor },
            vmItems: vmSlices,
            valueKey: 'pct',
            colorOrder
          });
          const totalPct = Math.min(100, vmUsed + finalHostPct);
          const dominant = slices.slice().sort((a, b) => b.pct - a.pct)[0];
          return { lp, socketIdx, nodeIdx, totalPct, vmUsed, hostPct: finalHostPct, slices, dominant, coreMeta: getCpuCoreTypeMeta(lp, mockThreadCount, null, hwProfile) };
        });
      }

    const isMockSharedDemo = !liveReport && !hostState.isLive && runningVms.length >= 2;
    const mockSharedVmNames = isMockSharedDemo
      ? runningVms.map((v) => String(v.name || '').trim()).filter(Boolean)
      : [];
    if (isMockSharedDemo) {
      lpRows = lpRows.map((row) => {
        const guestPct = Math.max(0, Math.min(98, row.vmUsed));
        const hostPct = Math.max(2, row.totalPct - guestPct);
        const guestItems = guestPct > 0 ? [{ vm: '__guest__', label: t('虚拟机'), pct: guestPct, color: guestColor }] : [];
        const slices = arrangeHostConsumers({
          hostItem: { vm: '__host__', label: t('宿主机'), pct: hostPct, color: hostColor },
          vmItems: guestItems,
          valueKey: 'pct',
          colorOrder
        });
        const dominant = slices.slice().sort((a, b) => b.pct - a.pct)[0] || { vm: '__host__', label: t('宿主机'), pct: hostPct, color: hostColor };
        return { ...row, hostPct, vmUsed: guestPct, slices, dominant };
      });
      runningVms = [];
    }

    const hasUnattributedGuest = lpRows.some((r) => r.slices.some((s) => s.vm === '__guest__' && s.pct > 0));
    const attributedNamesLower = new Set(runningVms.map((v) => String(v.name || '').trim().toLowerCase()).filter(Boolean));
    const sharedVmNames = Array.from(new Set(
      isMockSharedDemo
        ? mockSharedVmNames
        : (hostState.liveVms || [])
            .filter((v) => v.running && v.name && !attributedNamesLower.has(String(v.name).trim().toLowerCase()))
            .map((v) => String(v.name).trim())
    )).sort((a, b) => a.localeCompare(b));
    const isRootSched = String(liveReport?.schedulerType ?? '').toLowerCase() === 'root' || liveReport?.schedulerType === 2;
    const showGuestGroup = hasUnattributedGuest || (sharedVmNames.length >= 2 && !isRootSched);
    const validVmSet = new Set(['__host__', ...(showGuestGroup ? ['__guest__'] : []), ...runningVms.map((v) => v.name)]);
    const selectedVmSet = new Set((hostState.selectedLedVms || []).filter((k) => validVmSet.has(k)));
    const hoveredVmKey = hostState.hoveredLedVm && validVmSet.has(hostState.hoveredLedVm) ? hostState.hoveredLedVm : null;
    const focusVmSet = buildActiveFocusSet(hostState.selectedLedVms, hoveredVmKey, validVmSet);
    const isRightLegend = hostState.legendPlacement !== 'bottom';
    const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;
    if (hostState.selectedLedLp !== null && !lpRows.some((r) => r.lp === hostState.selectedLedLp)) {
      hostState.selectedLedLp = null;
    }

    const hostChipHtml = `
      <button type="button" class="host-led-chip ${selectedVmSet.has('__host__') ? 'is-selected' : ''} ${hoveredVmKey === '__host__' ? 'is-hovered' : ''}" data-host-led-vm="__host__" style="--led-color:${hostColor};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${t('宿主机')}</span>
      </button>
    `;
    const guestLimitationTip = t('仅根调度器支持查看每台虚拟机占用线程的情况');
    const guestInfoIconHtml = `<span class="fi host-led-group-info" data-guest-limit-info="1" data-guest-limit-tip="${esc(guestLimitationTip)}" aria-label="${esc(guestLimitationTip)}">&#xE946;</span>`;
    const guestInnerHtml = sharedVmNames.length > 0
      ? `<div class="host-led-pack-well">${sharedVmNames.map((name) => `<span class="host-led-pack-well-item">${esc(name)}</span>`).join('')}</div>`
      : '';
    const guestChipHtml = showGuestGroup ? `
      <button type="button" class="host-led-chip ${sharedVmNames.length > 0 ? 'is-grouped is-pack-recessed-well' : ''} ${selectedVmSet.has('__guest__') ? 'is-selected' : ''} ${hoveredVmKey === '__guest__' ? 'is-hovered' : ''}" data-host-led-vm="__guest__" style="--led-color:${guestColor};">
        <div class="host-led-chip-head">
          <span class="host-led-chip-head-left">
            <span class="host-led-swatch"></span>
            <span class="host-led-chip-name">${t('虚拟机')}</span>
          </span>
          ${guestInfoIconHtml}
        </div>
        ${guestInnerHtml}
      </button>
    ` : '';

    const aggregateCpuRows = (rows) => {
      const consumerTotals = new Map();
      rows.forEach((r) => {
        r.slices.forEach((s) => {
          if (s.pct <= 0) return;
          const prev = consumerTotals.get(s.vm);
          if (!prev) {
            consumerTotals.set(s.vm, { key: s.vm, name: s.label, slotIdx: s.slotIdx ?? 0, color: s.color, sum: s.pct });
          } else {
            prev.sum += s.pct;
          }
        });
      });
      const denom = Math.max(1, rows.length);
      const allList = Array.from(consumerTotals.values())
        .map((c) => ({
          key: c.key,
          name: c.name,
          slotIdx: c.slotIdx,
          kind: c.key === '__host__' ? 'host' : (c.key === '__guest__' || c.key === '__unattr__') ? 'tail' : 'vm',
          color: c.color,
          pct: Math.round(c.sum / denom)
        }))
        .filter((c) => c.pct > 0);
      const hostEntry = allList.find((c) => c.kind === 'host') || null;
      const vmEntries = allList.filter((c) => c.kind === 'vm');
      const tailEntries = allList
        .filter((c) => c.kind === 'tail')
        .sort((a, b) => (a.key === '__guest__' ? -1 : b.key === '__guest__' ? 1 : 0));
      const consumers = arrangeHostConsumers({
        hostItem: hostEntry,
        vmItems: vmEntries,
        tailItems: tailEntries,
        valueKey: 'pct',
        colorOrder
      });
      let totalPct = Math.min(100, consumers.reduce((acc, c) => acc + c.pct, 0));
      if (totalPct === 0 && rows.length > 0) {
        totalPct = Math.min(100, Math.round(rows.reduce((acc, r) => acc + r.totalPct, 0) / denom));
      }
      return { consumers, totalPct };
    };

    const globalCpuTotals = new Map();
    lpRows.forEach((r) => {
      r.slices.forEach((s) => {
        if (s.vm === '__host__' || s.vm === '__guest__' || s.vm === '__unattr__') return;
        globalCpuTotals.set(s.vm, (globalCpuTotals.get(s.vm) || 0) + (s.pct || 0));
      });
    });
    const legendVms = arrangeHostConsumers({
      hostItem: null,
      vmItems: runningVms.map((v) => ({
        ...v,
        totalPct: liveThreads && liveThreads.length > 0 ? (v.pct || 0) : (globalCpuTotals.get(v.name) || v.pct || 0)
      })),
      valueKey: 'totalPct',
      colorOrder
    });
    const vmChipsHtml = legendVms.map((v) => `
      <button type="button" class="host-led-chip ${selectedVmSet.has(v.name) ? 'is-selected' : ''} ${hoveredVmKey === v.name ? 'is-hovered' : ''}" data-host-led-vm="${esc(v.name)}" title="${esc(v.name)}" style="--led-color:${v.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(v.name)}</span>
      </button>
    `).join('');

    const hasIndividualVms = Boolean(vmChipsHtml && vmChipsHtml.trim());
    const legendHtml = isRightLegend
      ? `
        <div class="host-led-pin-host ${hasIndividualVms ? '' : 'is-no-individual'}">
          ${hostChipHtml}
          ${guestChipHtml}
        </div>
        ${hasIndividualVms ? `<div class="host-led-legend host-led-vm-scroll">${vmChipsHtml}</div>` : ''}
      `
      : `
        <div class="host-led-legend">
          ${hostChipHtml}
          ${guestChipHtml}
          ${vmChipsHtml}
        </div>
      `;

    const nodeGroupsMap = new Map();
    lpRows.forEach((r) => {
      const nIdx = Number.isFinite(r.nodeIdx) ? r.nodeIdx : 0;
      if (!nodeGroupsMap.has(nIdx)) nodeGroupsMap.set(nIdx, []);
      nodeGroupsMap.get(nIdx).push(r);
    });
    const numaNodes = Array.from(nodeGroupsMap.entries())
      .sort((a, b) => a[0] - b[0])
      .map(([nodeIdx, rows]) => {
        const sIdx = Number.isFinite(rows[0]?.socketIdx) ? rows[0].socketIdx : 0;
        const agg = aggregateCpuRows(rows);
        return {
          nodeIdx,
          socketIdx: sIdx,
          socketLabel: `CPU ${sIdx}`,
          label: `NUMA ${nodeIdx}`,
          rows,
          consumers: agg.consumers,
          totalPct: agg.totalPct
        };
      });

    const socketGroupsMap = new Map();
    numaNodes.forEach((node) => {
      if (!socketGroupsMap.has(node.socketIdx)) socketGroupsMap.set(node.socketIdx, []);
      socketGroupsMap.get(node.socketIdx).push(node);
    });
    const socketsList = Array.from(socketGroupsMap.entries())
      .sort((a, b) => a[0] - b[0])
      .map(([socketIdx, numas]) => {
        const rows = numas.flatMap((n) => n.rows);
        const agg = aggregateCpuRows(rows);
        return {
          socketIdx,
          label: `CPU ${socketIdx}`,
          model: socketBaseModel,
          numas,
          rows,
          consumers: agg.consumers,
          totalPct: agg.totalPct
        };
      });

    const coreFocused = hostState.selectedLedLp !== null;

    const getFocusedReadingMeta = (aggConsumers, fallbackPct, rows) => {
      if (!focusVmSet) {
        return { hasFocus: true, readingText: `${fallbackPct}%` };
      }
      const denom = Math.max(1, rows.length);
      const rawSum = rows.reduce(
        (acc, r) => acc + r.slices.reduce((sAcc, s) => (focusVmSet.has(s.vm) && s.pct > 0 ? sAcc + s.pct : sAcc), 0),
        0
      );
      const focusedPct = Math.min(100, Math.round(rawSum / denom));
      const matchedConsumers = aggConsumers.filter((c) => focusVmSet.has(c.key));
      const hasFocus = rawSum > 0 || matchedConsumers.length > 0;
      return { hasFocus, readingText: `${focusedPct}%` };
    };

    const renderThreadTile = (row) => {
      const isCoreSelected = hostState.selectedLedLp === row.lp;
      const matchedSlices = focusVmSet ? row.slices.filter((s) => focusVmSet.has(s.vm) && s.pct > 0) : [];
      const hasHovered = !focusVmSet || matchedSlices.length > 0;
      const isTileHighlighted = coreFocused ? isCoreSelected : (Boolean(focusVmSet) && hasHovered);
      const isTileDimmed = coreFocused ? !isCoreSelected : (Boolean(focusVmSet) && !hasHovered);
      const focusSlice = focusVmSet ? (matchedSlices[0] || null) : row.dominant;
      const focusColor = focusSlice?.color || row.dominant.color;
      const displayPct = focusVmSet
        ? Math.min(100, matchedSlices.reduce((sum, s) => sum + s.pct, 0))
        : row.totalPct;
      const tipSub = row.coreMeta.label || '';
      const fullTipJson = JSON.stringify({
        lp: row.lp,
        totalPct: row.totalPct,
        coreTypeLabel: tipSub,
        slices: row.slices.filter((s) => s.pct > 0).map((s) => ({ key: s.vm, label: s.label, pct: s.pct, color: s.color }))
      });

      const tileCls = [
        'host-cpu-bar-tile',
        isTileDimmed ? 'is-dimmed' : '',
        isTileHighlighted ? 'is-highlighted' : '',
        isCoreSelected ? 'is-core-selected' : ''
      ].filter(Boolean).join(' ');
      const barHtml = renderHostSegmentedBarHtml({
        slices: row.slices,
        focusKeys: focusVmSet,
        attrName: 'data-host-led-vm',
        getKey: (s) => s.vm,
        getVal: (s) => s.pct
      });
      return `
        <div class="${tileCls}" style="--led-color:${focusColor};" data-led-lp="${row.lp}" data-led-tip="${esc(fullTipJson)}">
          <div class="host-led-tile-head">
            <span class="host-led-lp-wrap">
              <span class="host-led-lp">${tf('线程 {0}', row.lp)}</span>
              ${row.coreMeta.badgeHtml}
            </span>
            <span class="host-led-pct">${displayPct}%</span>
          </div>
          ${barHtml}
        </div>
      `;
    };

    const renderThreadGridHtml = (rows, inNuma = false) => {
      const len = rows.length;
      const colCls = 'is-cols-4';
      const denseCls = len > 16 || inNuma ? 'is-cpu-dense' : '';
      const numaCls = inNuma ? 'is-in-numa' : '';
      return `<div class="host-cpu-subgrid ${colCls} ${denseCls} ${numaCls}">${rows.map(renderThreadTile).join('')}</div>`;
    };

    const isMultiSocket = socketsList.length > 1;
    const stageInnerHtml = socketsList
      .map((sock) => {
        const sockMeta = getFocusedReadingMeta(sock.consumers, sock.totalPct, sock.rows);
        const hasMultipleNumasInSocket = sock.numas.length > 1;
        const inlineNumaHtml = isMultiSocket && !hasMultipleNumasInSocket
          ? `<span class="host-cpu-head-numa">${esc(sock.numas[0].label)}</span>`
          : '';
        const headTitleHtml = isMultiSocket
          ? `<span class="host-gpu-head-idx">${esc(sock.label)}</span><span class="host-gpu-head-model" title="${esc(sock.model)}">${esc(sock.model)}</span>`
          : `<span class="host-gpu-head-idx host-cpu-single-model" title="${esc(sock.model)}">${esc(sock.model)}</span>`;
        const bodyHtmlInner = hasMultipleNumasInSocket
          ? `<div class="host-cpu-numa-list">${sock.numas
              .map((node) => {
                const nMeta = getFocusedReadingMeta(node.consumers, node.totalPct, node.rows);
                return `
                  <div class="host-cpu-numa-sub ${nMeta.hasFocus ? '' : 'is-dimmed'}" data-cpu-node="${node.nodeIdx}" data-cpu-socket="${sock.socketIdx}">
                    <div class="host-cpu-numa-subhead">
                      <span class="host-cpu-numa-title">${esc(node.label)}</span>
                      <span class="host-cpu-numa-pct">${esc(nMeta.readingText)}</span>
                    </div>
                    ${renderThreadGridHtml(node.rows, true)}
                  </div>
                `;
              })
              .join('')}</div>`
          : renderThreadGridHtml(sock.rows, false);

        return `
          <div class="host-cpu-section ${sockMeta.hasFocus ? '' : 'is-dimmed'}" data-cpu-socket="${sock.socketIdx}">
            <div class="host-cpu-head">
              <div class="host-gpu-head-left">
                <div class="host-gpu-head-icon"><span class="fi" style="transform:rotate(90deg);display:inline-block;">&#xF58E;</span></div>
                <div class="host-gpu-head-title-row">
                  ${headTitleHtml}
                  ${inlineNumaHtml}
                </div>
              </div>
              <div class="host-share-reading-col">
                <span class="host-share-reading">${esc(sockMeta.readingText)}</span>
              </div>
            </div>
            ${bodyHtmlInner}
          </div>
        `;
      })
      .join('');

    const stageHtml = `<div class="host-share-stage is-cpu-stage">${stageInnerHtml}</div>`;

      bodyHtml = `
        <div class="host-rel-wrap ${isRightLegend ? 'is-legend-right' : ''} ${hlCls}">
          ${stageHtml}
          <div class="host-rel-summary-box">
            ${legendHtml}
          </div>
        </div>
      `;
  } else if (sel.kind === 'mem') {
    const mem = buildHostMemoryBreakdown();
    const validMemKeys = new Set(mem.orderedItems.map((it) => it.key));
    const hoveredMem = hostState.hoveredMemKey && validMemKeys.has(hostState.hoveredMemKey) ? hostState.hoveredMemKey : null;
    const focusMemSet = buildActiveFocusSet(hostState.selectedMemKeys, hoveredMem, validMemKeys);
    const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;

    bodyHtml = renderHostMemoryOverview(mem, focusMemSet, hoveredMem, hlCls);
  } else if (sel.kind === 'gpu' || sel.kind === 'npu') {
    const gpuData = buildHostGpuBreakdown(sel.kind);
    const validGpuKeys = new Set(gpuData.orderedItems.map((it) => it.key));
    const hoveredGpu = hostState.hoveredGpuKey && validGpuKeys.has(hostState.hoveredGpuKey) ? hostState.hoveredGpuKey : null;
    const focusGpuSet = buildActiveFocusSet(hostState.selectedGpuKeys, hoveredGpu, validGpuKeys);
    bodyHtml = renderHostGpuOverview(gpuData, focusGpuSet, hoveredGpu);
  } else if (sel.kind === 'storage') {
    const storageData = buildHostStorageBreakdown();
    const validStorageKeys = new Set(storageData.orderedItems.map((it) => it.key));
    const hoveredStorage = hostState.hoveredStorageKey && validStorageKeys.has(hostState.hoveredStorageKey) ? hostState.hoveredStorageKey : null;
    const focusStorageSet = buildActiveFocusSet(hostState.selectedStorageKeys, hoveredStorage, validStorageKeys);
    bodyHtml = renderHostStorageOverview(storageData, focusStorageSet, hoveredStorage);
  } else if (sel.kind === 'net') {
    bodyHtml = renderHostNetworkOverview();
  }

  const overviewNav = [
    { key: 'env', label: t('环境'), glyph: '&#xE9D5;' },
    { key: 'cpu', label: 'CPU', glyph: '&#xF58E;', rotate: 90 },
    { key: 'mem', label: t('内存'), glyph: '&#xEEA0;' },
    { key: 'gpu', label: 'GPU', glyph: '&#xF211;' },
    { key: 'npu', label: 'NPU', customIcon: 'npu' },
    { key: 'storage', label: t('存储'), glyph: '&#xEDA2;' },
    { key: 'net', label: t('网络'), glyph: '&#xE839;' }
  ];
  const activeOverviewKey = overviewNav.some((item) => item.key === sel.kind) ? sel.kind : 'env';
  const isTopo = activeOverviewKey === 'net';
  const overviewNavHtml = overviewNav
    .map((item) => {
      const iconHtml = item.customIcon === 'npu'
        ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;flex-shrink:0;">${renderNpuNavigationIconSvg()}</span>`
        : item.rotate
          ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;flex-shrink:0;"><span class="fi" style="transform:rotate(${item.rotate}deg);display:inline-block;">${item.glyph}</span></span>`
          : `<span class="fi subnav-icon" style="flex-shrink:0;">${item.glyph}</span>`;
      return `<button type="button" class="subnav-btn ${activeOverviewKey === item.key ? 'selected' : ''}" aria-pressed="${activeOverviewKey === item.key}" data-overview-resource="${item.key}">${iconHtml}<span>${item.label}</span></button>`;
    })
    .join('');
  return `
    <div class="vm-settings-area is-host-overview-area${isTopo ? ' is-host-topo-mode' : ''}">
      <div class="settings-subnav">${overviewNavHtml}</div>
      <div class="vm-settings-right">
        <div class="settings-host-scroll">${bodyHtml}</div>
      </div>
    </div>`;
}

// ============================================================================
// 环境要求自检（嵌入总览左侧第一项）
// ============================================================================
const HOST_ENV_HYPERV_STATES = [
  {
    key: 'ready',
    get group() { return t('运行与就绪'); },
    get label() { return t('正常就绪'); },
    get kvLabel() { return t('已启用'); },
    status: 'ok',
    hvActive: true,
    get infoText() { return t('虚拟机监控程序与 Hyper-V 管理服务均运行正常'); },
    action: { get label() { return t('禁用'); }, cls: '', disabled: false, op: 'disable' }
  },
  {
    key: 'pending-enable',
    get group() { return t('待重启过渡'); },
    get label() { return t('待重启启用'); },
    get kvLabel() { return t('待重启启用'); },
    status: 'warn',
    hvActive: false,
    get infoText() { return t('已配置启用 Hyper-V，重启宿主机后生效'); },
    action: { get label() { return t('待重启'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'pending-disable',
    get group() { return t('待重启过渡'); },
    get label() { return t('待重启停用'); },
    get kvLabel() { return t('待重启停用'); },
    status: 'warn',
    hvActive: true,
    get infoText() { return t('当前会话中的虚拟机监控程序仍在运行，重启宿主机后将停用'); },
    action: { get label() { return t('待重启'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'inactive',
    get group() { return t('未启用或未安装'); },
    get label() { return t('未启用'); },
    get kvLabel() { return t('未启用'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('虚拟机监控程序未运行。启用 Hyper-V 可配置所需的 Windows 功能和引导设置。'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'not-installed',
    get group() { return t('未启用或未安装'); },
    get label() { return t('组件未安装'); },
    get kvLabel() { return t('未启用'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('虚拟机监控程序未运行。启用 Hyper-V 可配置所需的 Windows 功能和引导设置。'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'bcd-off',
    get group() { return t('未启用或未安装'); },
    get label() { return t('BCD 启动项已关闭'); },
    get kvLabel() { return t('未启用'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('虚拟机监控程序未运行。启用 Hyper-V 可配置所需的 Windows 功能和引导设置。'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'vmms-stopped',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('管理服务已停止'); },
    get kvLabel() { return t('服务未运行'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('Hyper-V 管理服务未运行，可尝试启动服务以恢复管理功能'); },
    action: { get label() { return t('启动服务'); }, cls: 'accent', disabled: false, op: 'start-vmms' }
  },
  {
    key: 'vmms-disabled',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('管理服务被禁用'); },
    get kvLabel() { return t('服务已禁用'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('Hyper-V 管理服务已禁用。请先更改启动类型，再启动服务。'); },
    action: null
  },
  {
    key: 'vmms-exe-missing',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('管理服务程序缺失'); },
    get kvLabel() { return t('组件文件缺失'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('未找到 Hyper-V 管理服务程序文件，请修复 Hyper-V 组件'); },
    action: null
  },
  {
    key: 'vmms-missing',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('未找到管理服务'); },
    get kvLabel() { return t('未找到服务'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('未找到 Hyper-V 管理服务，请启用 Hyper-V 以安装所需组件'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'wmi-error',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('管理接口异常'); },
    get kvLabel() { return t('管理接口异常'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('Hyper-V 管理服务已运行，但管理接口暂不可用'); },
    action: null
  },
  {
    key: 'unsupported',
    get group() { return t('不支持与未知'); },
    get label() { return t('系统不支持'); },
    get kvLabel() { return t('系统不支持'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('当前系统缺少可用的 Hyper-V 安装组件'); },
    action: null
  },
  {
    key: 'unknown',
    get group() { return t('不支持与未知'); },
    get label() { return t('状态未知'); },
    get kvLabel() { return t('状态未知'); },
    status: 'unknown',
    hvActive: false,
    get infoText() { return t('无法确认当前 Hyper-V 状态'); },
    action: null
  }
];

function getHyperVServiceStateMeta(key) {
  return HOST_ENV_HYPERV_STATES.find((item) => item.key === key) || HOST_ENV_HYPERV_STATES.find((item) => item.key === 'unknown') || HOST_ENV_HYPERV_STATES[0];
}

export function resolveHyperVRowFromState() {
  const stateKey = hostState.hyperVServiceState;
  const diag = hostState.hyperVDiagnostics;
  const unsupportedReason = String(hostState.hyperVUnsupportedReason || '').trim();
  const normState = (v) => String(v ?? '').trim().toLowerCase();
  const isReady = Boolean(diag && (diag.isReady ?? diag.IsReady));
  const hvCheck = diag?.hypervisor ?? diag?.Hypervisor ?? null;
  const vmmsCheck = diag?.vmms ?? diag?.Vmms ?? null;
  const wmiCheck = diag?.wmi ?? diag?.Wmi ?? null;

  if (stateKey === 'pending-enable' && !isReady) {
    return getHyperVServiceStateMeta('pending-enable');
  }
  if (stateKey === 'pending-disable' && (!hvCheck || normState(hvCheck.state ?? hvCheck.State) === 'passed')) {
    return getHyperVServiceStateMeta('pending-disable');
  }

  if (diag && typeof diag === 'object' && (hvCheck || vmmsCheck || wmiCheck || 'isReady' in diag || 'IsReady' in diag)) {
    if (isReady) return getHyperVServiceStateMeta('ready');
    const hvState = normState(hvCheck?.state ?? hvCheck?.State);
    if (hvState === 'notready' || hvState === 'not_ready' || hvState === 'failed') {
      if (unsupportedReason) {
        return { key: 'unsupported', status: 'fail', infoText: sanitizeEnvDiagnosticText(unsupportedReason), action: null };
      }
      return getHyperVServiceStateMeta('inactive');
    }
    if (hvState && hvState !== 'passed') {
      return { key: 'unknown', status: 'unknown', infoText: sanitizeEnvDiagnosticText(hvCheck?.message ?? hvCheck?.Message), action: null };
    }
    const vmmsState = normState(vmmsCheck?.state ?? vmmsCheck?.State);
    const vmmsKind = normState(vmmsCheck?.diagnosticKind ?? vmmsCheck?.DiagnosticKind);
    if (vmmsState === 'notready' || vmmsState === 'not_ready' || vmmsState === 'failed') {
      if (vmmsKind === 'notrunning' || vmmsKind === 'not_running') return getHyperVServiceStateMeta('vmms-stopped');
      if (vmmsKind === 'servicedisabled' || vmmsKind === 'service_disabled') return getHyperVServiceStateMeta('vmms-disabled');
      if (vmmsKind === 'executablemissing' || vmmsKind === 'executable_missing') {
        const imgPath = String(
          diag?.vmmsService?.image?.resolvedPath ??
          diag?.VmmsService?.Image?.ResolvedPath ??
          ''
        ).trim();
        return {
          key: 'vmms-exe-missing',
          status: 'fail',
          infoText: imgPath
            ? tf('未在 {0} 找到 Hyper-V 管理服务程序文件，请修复 Hyper-V 组件', imgPath)
            : t('未找到 Hyper-V 管理服务程序文件，请修复 Hyper-V 组件'),
          action: null
        };
      }
      if (vmmsKind === 'notfound' || vmmsKind === 'not_found') return getHyperVServiceStateMeta('vmms-missing');
      return { key: 'unknown', status: 'fail', infoText: sanitizeEnvDiagnosticText(vmmsCheck?.message ?? vmmsCheck?.Message), action: null };
    }
    if (vmmsState && vmmsState !== 'passed') {
      return { key: 'unknown', status: 'unknown', infoText: sanitizeEnvDiagnosticText(vmmsCheck?.message ?? vmmsCheck?.Message), action: null };
    }
    const wmiKind = normState(wmiCheck?.diagnosticKind ?? wmiCheck?.DiagnosticKind);
    if (wmiKind === 'timeout' || wmiKind === 'accessdenied' || wmiKind === 'access_denied') {
      return { key: 'wmi-error', status: 'unknown', infoText: sanitizeEnvDiagnosticText(wmiCheck?.message ?? wmiCheck?.Message), action: null };
    }
    return getHyperVServiceStateMeta('wmi-error');
  }

  const base = getHyperVServiceStateMeta(stateKey);
  const customMsg = String(hostState.hyperVServiceMessage || '').trim();
  if (customMsg && (base.key === 'unknown' || base.key === 'wmi-error' || base.key === 'unsupported' || base.key === 'vmms-exe-missing')) {
    return { ...base, infoText: sanitizeEnvDiagnosticText(customMsg) };
  }
  return base;
}

function renderEnvSectionHtml() {
  const statusRowHtml = (status, label, { infoText = '', actionHtml = '' } = {}) => {
    const norm = status === true ? 'ok' : status === false ? 'fail' : status == null ? 'unknown' : status;
    const iconCls = norm === 'ok' ? 'is-ok' : norm === 'warn' ? 'is-warn' : norm === 'fail' ? 'is-fail' : 'is-muted';
    const iconHtml =
      norm === 'warn'
        ? `<span class="host-platform-status-icon ${iconCls}" aria-hidden="true"><span class="fi-warn-circle"><span class="fi fi-warn-circle-bg">&#xF136;</span><span class="fi fi-warn-circle-fg">&#xF13C;</span></span></span>`
        : `<span class="fi host-platform-status-icon ${iconCls}">${
            norm === 'ok' ? '&#xEC61;' : norm === 'fail' ? '&#xEB90;' : '&#xE9CE;'
          }</span>`;
    const infoBtnHtml = infoText
      ? `<button type="button" class="setting-info-btn" data-info-desc="${esc(infoText)}" title="${esc(infoText)}"><span class="fi" style="font-size:15px;">&#xE946;</span></button>`
      : '';
    return `
      <div class="isa-card host-env-card">
        <div class="host-platform-row">
          <div class="host-platform-left">
            ${iconHtml}
            <div class="setting-label-grid">
              <span class="host-platform-label">${esc(label)}</span>
              ${infoBtnHtml}
            </div>
          </div>
          ${actionHtml}
        </div>
      </div>
    `;
  };
  const pendingSw = hostState.pendingProductSwitch;
  const isPendingConfirmed = Boolean(pendingSw && (pendingSw.isConfirmed ?? pendingSw.IsConfirmed));
  const pendingTarget = String(pendingSw?.targetType ?? pendingSw?.TargetType ?? '').trim();
  const demoPending = !hostState.isLive && Boolean(hostState.saved.serverProductTypeSpoof) !== Boolean(hostState.isWindowsServer);
  const hvMeta = resolveHyperVRowFromState();
  const isArm64 = /arm64/i.test(String(HOST_SYS.arch || ''));
  const cpuVirtInfo = hostState.cpuVirtOk
    ? t('硬件虚拟化已启用，CPU 支持运行 Hyper-V 虚拟机')
    : t('未检测到硬件虚拟化支持。请在 BIOS 或 UEFI 中启用虚拟化。如果宿主机本身是虚拟机，请启用嵌套虚拟化。');
  const gpuPvInfo = hostState.gpuPvOk
    ? t('GPU-PV 需要 Windows 10 1803 (Build 17134) 及以上版本')
    : t('当前系统版本低于 GPU-PV 所需的 Windows 10 1803 (Build 17134)');
  const iommuInfo = hostState.iommuOk
    ? t('宿主机检测到硬件 DMA 保护，满足 PCIe 设备直通的地址隔离要求')
    : t('未检测到硬件 DMA 保护，请在宿主机固件中启用 IOMMU 或 SMMU');
  const serverInfo = isPendingConfirmed && pendingTarget
    ? tf('原生 PCIe 设备直通 (DDA) 需要 Windows Server。宿主机已配置切换为 {0}，重启后生效。', pendingTarget)
    : demoPending
      ? tf('原生 PCIe 设备直通 (DDA) 需要 Windows Server。宿主机已配置切换为 {0}，重启后生效。', hostState.saved.serverProductTypeSpoof ? 'ServerNT' : 'WinNT')
      : hostState.isWindowsServer
        ? t('当前宿主机属于 Windows Server 产品类型，支持原生 PCIe 设备直通 (DDA)')
        : t('当前宿主机属于工作站产品类型，原生 PCIe 设备直通 (DDA) 需要 Windows Server');
  const hypervActionHtml = hvMeta.action
    ? `<button type="button" class="winui-btn ${hvMeta.action.cls || ''}" id="hostToggleHyperVBtn"${hvMeta.action.disabled ? ' disabled' : ''} style="flex-shrink:0;padding:0 14px;">${esc(hvMeta.action.label)}</button>`
    : '';
  return `
    <div class="proc-group-stack host-env-stack">
      <div class="host-platform-group">
        <div class="host-platform-group-title">${t('基本要求')}</div>
        ${statusRowHtml(hostState.cpuVirtOk, t('CPU 虚拟化'), { infoText: cpuVirtInfo })}
        ${statusRowHtml(hvMeta.status, t('Hyper-V 服务'), {
          infoText: hvMeta.infoText,
          actionHtml: hypervActionHtml
        })}
      </div>
      <div class="host-platform-group">
        <div class="host-platform-group-title">${t('GPU-PV 要求')}</div>
        ${statusRowHtml(hostState.gpuPvOk, tf('系统版本：{0}', t(HOST_SYS.os)), {
          infoText: gpuPvInfo
        })}
      </div>
      <div class="host-platform-group">
        <div class="host-platform-group-title">${t('PCIe 直通要求')}</div>
        ${statusRowHtml(hostState.iommuOk, isArm64 ? t('SMMU 状态') : t('IOMMU 状态'), {
          infoText: iommuInfo
        })}
        ${statusRowHtml(hostState.isWindowsServer, t('属于 Windows Server 系统'), {
          infoText: serverInfo
        })}
      </div>
    </div>
  `;
}

// ============================================================================
// Tab 4: 设置 (Left Subnav + Single-Row WinUI Settings Cards)
// ============================================================================
function policySwitchCardHtml(key, title, desc, { disabled = false, disabledReason = '', reasonTone = 'action', checkedOverride = undefined } = {}) {
  const rawVal = checkedOverride !== undefined ? checkedOverride : hostState.draft[key];
  const isUnknown = rawVal === null;
  const isDisabled = Boolean(disabled) || isUnknown || Boolean(hostState.policyBusy);
  const on = rawVal === true;
  return `
    <div class="isa-card uniform-1row ${isDisabled ? 'is-disabled' : ''}">
      <div class="isa-card-row">
        ${labelHtml(title, desc, disabledReason, reasonTone)}
        <div class="winui-switch ${on ? 'on' : ''} ${isDisabled ? 'disabled' : ''}" data-host-draft-switch="${key}" role="switch" aria-checked="${on}" aria-disabled="${isDisabled}" tabindex="${isDisabled ? -1 : 0}">
          <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
        </div>
      </div>
    </div>
  `;
}

function renderPolicyTab() {
  const subnav = [
    { key: 'general', label: t('常规'), glyph: '&#xE713;' },
    { key: 'scheduler', label: t('CPU 调度'), glyph: '&#xF58E;', rotate: 90 },
    { key: 'compat', label: t('高级'), glyph: '&#xEC7A;' }
  ];

  const isBusy = Boolean(hostState.policyBusy);
  const activeSub = subnav.some((s) => s.key === hostState.policySub) ? hostState.policySub : 'general';
  const subHtml = subnav
    .map((s) => {
      const iconHtml = s.rotate
        ? `<span class="subnav-icon" style="display:inline-flex;align-items:center;justify-content:center;width:18px;height:18px;flex-shrink:0;"><span class="fi" style="transform:rotate(${s.rotate}deg);display:inline-block;">${s.glyph}</span></span>`
        : `<span class="fi subnav-icon" style="flex-shrink:0;">${s.glyph}</span>`;
      return `
      <button type="button" class="subnav-btn ${activeSub === s.key ? 'selected' : ''}" aria-pressed="${activeSub === s.key}" data-host-policy-sub="${s.key}">
        ${iconHtml}<span>${esc(s.label)}</span>
      </button>
    `;
    })
    .join('');

  let contentHtml = '';
  if (activeSub === 'general') {
    const macDirty = isMacPoolDirty();
    const isDefaultMac = isMacPoolDefault();
    contentHtml = `
      <div class="proc-group-stack">
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${labelHtml(t('虚拟机默认位置'), t('配置文件与新创建的虚拟磁盘默认存放在同一目录'))}
            <div class="host-path-row" style="flex-shrink:0;">
              <input type="text" class="winui-textbox" id="hostDefaultVmPathInput" style="width:298px;flex:0 0 298px;height:36px;font-size:14px;" value="${esc(hostState.draft.defaultVmPath)}" readonly />
              <button type="button" class="winui-btn" data-host-pick="vm" ${isBusy ? 'disabled' : ''}>${t('选择')}</button>
            </div>
          </div>
        </div>
        ${policySwitchCardHtml('enhancedSession', t('增强会话模式'), t('主机侧许可：允许虚拟机控制台通过增强会话连接'))}
        ${policySwitchCardHtml('volumeAutoMount', t('插入磁盘自动挂载盘符'), t('控制 Windows 检测到新磁盘或新分区时是否自动分配盘符并挂载。关闭后，新接入的卷不会自动显示盘符，需要手动分配。'))}
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${labelHtml(t('全局动态 MAC 地址池'), t('设置虚拟机使用动态 MAC 地址时的分配范围。局域网内有多台 Hyper-V 宿主机时，建议错开号段避免地址冲突。'))}
            <div class="host-mac-row" style="flex-shrink:0;">
              <input type="text" class="winui-textbox host-mac-input" style="height:36px;font-family:inherit;text-align:left;font-size:14px;" id="hostMacMinInput" maxlength="17" placeholder="00-15-5D-01-00-00" value="${esc(hostState.draft.macMin)}" ${isBusy ? 'disabled' : ''} />
              <span class="host-mac-arrow">→</span>
              <input type="text" class="winui-textbox host-mac-input" style="height:36px;font-family:inherit;text-align:left;font-size:14px;" id="hostMacMaxInput" maxlength="17" placeholder="00-15-5D-01-FF-FF" value="${esc(hostState.draft.macMax)}" ${isBusy ? 'disabled' : ''} />
              <button type="button" class="winui-btn" id="hostResetMacBtn" ${isDefaultMac || isBusy ? 'disabled' : ''}>${t('恢复默认')}</button>
              <button type="button" class="winui-btn accent" id="hostSaveMacBtn" ${!macDirty || isBusy ? 'disabled' : ''}>${t('保存')}</button>
            </div>
          </div>
        </div>
      </div>
    `;
  } else if (activeSub === 'scheduler') {
    const schedBtns = SCHEDULER_OPTIONS.map(
      (o) => `<button type="button" class="isa-pill-btn ${hostState.draft.scheduler === o.value ? 'active' : ''}" data-host-sched="${o.value}" ${isBusy ? 'disabled' : ''}>${esc(o.label)}</button>`
    ).join('');
    const schedMismatch =
      Boolean(hostState.runningScheduler) &&
      Boolean(hostState.saved.scheduler) &&
      String(hostState.runningScheduler).toLowerCase() !== String(hostState.saved.scheduler).toLowerCase();
    const schedMismatchHtml = schedMismatch
      ? `<div class="host-sched-mismatch" style="margin-top:4px;font-size:12px;color:var(--SystemFillColorCautionBrush);">${tf('下次启动配置：{0}（当前正在运行：{1}）', esc(getSchedulerLabel(hostState.saved.scheduler, true)), esc(getSchedulerLabel(hostState.runningScheduler, true)))}</div>`
      : '';
    const schedGuides = [
      {
        value: 'Classic',
        title: t('经典调度器'),
        selectedCores: [0, 1, 2, 3],
        isAuto: false,
        body: t('由 Hypervisor 调度，可自由分配所有线程，多个虚拟机可能会共用同一个线程。适合个人高性能场景，支持 CPU 组、CPU 配额、权重和预留。')
      },
      {
        value: 'Core',
        title: t('核心调度器'),
        selectedCores: [0, 2],
        isAuto: false,
        body: t('由 Hypervisor 调度，同一个物理核心的所有线程只分给同一台虚拟机。适合多机隔离、服务器场景，支持 CPU 组、CPU 配额、权重和预留。')
      },
      {
        value: 'Root',
        title: t('根调度器'),
        selectedCores: [],
        isAuto: true,
        body: t('由系统内核调度，能识别大小核并动态调节功耗与性能。不支持 CPU 组、CPU 配额、权重和预留，核心绑定通过宿主机进程亲和性实现。')
      }
    ];
    const schedGuideHtml = schedGuides
      .map((g) => {
        const tilesHtml = [0, 1, 2, 3]
          .map(
            (core) => `
            <div class="cpu-affinity-tile is-demo ${g.selectedCores.includes(core) ? 'selected' : ''}" aria-hidden="true">
              <span class="cpu-affinity-num">${core}</span>
            </div>
          `
          )
          .join('');
        return `
        <div class="host-sched-guide-item ${hostState.draft.scheduler === g.value ? 'is-active' : ''}">
          <div class="host-sched-guide-title">${esc(g.title)}</div>
          <div class="host-sched-demo-wrap ${g.isAuto ? 'is-auto' : ''}">
            <div class="host-sched-demo-grid">${tilesHtml}</div>
            ${g.isAuto ? '<span class="host-sched-demo-auto">Auto</span>' : ''}
          </div>
          <p class="host-sched-guide-body">${esc(g.body)}</p>
        </div>
      `;
      })
      .join('');
    contentHtml = `
      <div class="proc-group-stack">
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            <div class="host-sched-label-col" style="display:flex;flex-direction:column;min-width:0;flex:1;">
              ${labelHtml(t('调度器'), t('经典 / 核心 / 根三种 Hyper-V CPU 调度模式，更改后需重启宿主机生效'))}
              ${schedMismatchHtml}
            </div>
            <div class="isa-pill-track cols-3" style="width:310px;flex-shrink:0;">${schedBtns}</div>
          </div>
        </div>
        <div class="isa-card">
          <div class="host-sched-guide">${schedGuideHtml}</div>
        </div>
        ${policySwitchCardHtml('numaSpanning', t('NUMA 跨越'), t('仅对多 NUMA 节点 CPU 生效。开启后允许虚拟机跨节点分配内存，但会增加内存延迟。'))}
      </div>
    `;
  } else {
    const nvmeUnsupported = hostState.nativeNvmeSupported === false;
    const nvmeDisabled = nvmeUnsupported || hostState.nativeNvmeSupported === null || hostState.draft.nativeNvme === null;
    const nvmeReason = nvmeUnsupported ? t('仅支持 Windows Build 26100 及以上系统') : '';
    const serverEffective = resolveEffectiveServerProductSwitch();
    const serverApplicable = hostState.serverSwitchApplicable !== false;
    const serverDisabled =
      !serverApplicable ||
      hostState.productSwitchReadError != null ||
      hostState.canApplyProductSwitch === false ||
      serverEffective === null;
    let serverDisabledReason = '';
    if (hostState.isGenuineServerSystem) {
      serverDisabledReason = t('当前已是 Windows Server 系统，无需切换。');
    } else if (!serverApplicable) {
      serverDisabledReason = hostState.hostEditionId
        ? tf('当前系统版本（{0}）不支持切换为服务器版标识。', hostState.hostEditionId)
        : t('当前系统版本不支持切换为服务器版标识。');
    } else if (hostState.productSwitchReadError != null) {
      serverDisabledReason = tf('无法读取当前系统切换状态：{0}', String(hostState.productSwitchReadError));
    } else if (hostState.pendingProductSwitch != null) {
      serverDisabledReason = t('已提交系统标识切换，请重启宿主机使其生效。');
    }
    contentHtml = `
      <div class="proc-group-stack">
        ${policySwitchCardHtml('pciePolicyUnlocked', t('解锁消费级硬件限制'), t('关闭安全与受支持设备分配检查，使消费级或未认证硬件也能启用 GPU 分区或设备直通'))}
        ${policySwitchCardHtml('nativeNvme', t('主机原生 NVMe'), t('绕过传统的 SCSI 转换层，用原生 NVMe 驱动访问固态硬盘以提升随机读写性能。需重启宿主机生效，部分设备可能不兼容。'), { disabled: nvmeDisabled, disabledReason: nvmeReason, reasonTone: 'hard' })}
        ${policySwitchCardHtml('openHclFirmware', t('从文件加载 OpenHCL 固件'), t('允许 Hyper-V 从本地文件加载自定义的 OpenHCL 或 IGVM 固件，用于自定义虚拟机引导环境'))}
        ${policySwitchCardHtml('serverProductTypeSpoof', t('切换系统为服务器版本'), t('切换为服务器版系统标识，用于解锁 PCIe 直通等 Hyper-V 能力，切换后需重启宿主机生效。'), { disabled: serverDisabled, disabledReason: serverDisabledReason, reasonTone: !serverApplicable ? 'hard' : 'soft', checkedOverride: serverEffective })}
      </div>
    `;
  }

  return `
    <div class="vm-settings-area is-host-policy-area">
      <div class="settings-subnav">${subHtml}</div>
      <div class="vm-settings-right">
        <div class="host-policy-busy-bar" role="progressbar" aria-label="${esc(t('正在应用设置'))}" ${isBusy ? '' : 'hidden'} style="height:2px;width:100%;overflow:hidden;position:relative;flex-shrink:0;"><div class="host-policy-busy-bar-indicator"></div></div>
        <div class="settings-host-scroll">${contentHtml}</div>
      </div>
    </div>
  `;
}

export function getHostTabs() {
  return HOST_TABS_BASE;
}

export function renderBodyByActiveTab() {
  switch (hostState.activeTab) {
    case 'policy':
      return renderPolicyTab();
    case 'overview':
    default:
      return renderResourceTab();
  }
}
