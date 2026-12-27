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
  hostState,
  isMacPoolDefault,
  isMacPoolDirty,
  labelHtml,
  readNullableFloat,
  renderHostSegmentedBarHtml,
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
    get infoText() { return t('Hyper-V 服务运行正常'); },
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
    action: { get label() { return t('启用'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'pending-disable',
    get group() { return t('待重启过渡'); },
    get label() { return t('待重启停用'); },
    get kvLabel() { return t('待重启停用'); },
    status: 'warn',
    hvActive: true,
    get infoText() { return t('已配置禁用 Hyper-V，重启宿主机后生效'); },
    action: { get label() { return t('禁用'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'inactive',
    get group() { return t('未启用或未安装'); },
    get label() { return t('未启用'); },
    get kvLabel() { return t('未启用'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('Hyper-V 未启用，点击启用以配置所需组件'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'not-installed',
    get group() { return t('未启用或未安装'); },
    get label() { return t('组件未安装'); },
    get kvLabel() { return t('未启用'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('Hyper-V 未启用，点击启用以配置所需组件'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'bcd-off',
    get group() { return t('未启用或未安装'); },
    get label() { return t('BCD 启动项已关闭'); },
    get kvLabel() { return t('未启用'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('Hyper-V 未启用，点击启用以配置所需组件'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'enable' }
  },
  {
    key: 'vmms-stopped',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('管理服务已停止'); },
    get kvLabel() { return t('服务未运行'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('Hyper-V 管理服务未运行，点击启用以启动服务'); },
    action: { get label() { return t('启用'); }, cls: 'accent', disabled: false, op: 'start-vmms' }
  },
  {
    key: 'vmms-disabled',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('管理服务被禁用'); },
    get kvLabel() { return t('服务已禁用'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('Hyper-V 管理服务已禁用，请先更改服务启动类型'); },
    action: { get label() { return t('启用'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'vmms-exe-missing',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('管理服务程序缺失'); },
    get kvLabel() { return t('组件文件缺失'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('未找到 Hyper-V 管理服务文件，请修复 Hyper-V 组件'); },
    action: { get label() { return t('启用'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'vmms-missing',
    get group() { return t('仅服务 / WMI 异常'); },
    get label() { return t('未找到管理服务'); },
    get kvLabel() { return t('未找到服务'); },
    status: 'fail',
    hvActive: true,
    get infoText() { return t('未找到 Hyper-V 管理服务，点击启用以安装组件'); },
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
    action: { get label() { return t('启用'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'unsupported',
    get group() { return t('不支持与未知'); },
    get label() { return t('系统不支持'); },
    get kvLabel() { return t('系统不支持'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('当前系统缺少可用的 Hyper-V 安装组件'); },
    action: { get label() { return t('启用'); }, cls: '', disabled: true, op: 'none' }
  },
  {
    key: 'unknown',
    get group() { return t('不支持与未知'); },
    get label() { return t('状态未知'); },
    get kvLabel() { return t('状态未知'); },
    status: 'fail',
    hvActive: false,
    get infoText() { return t('无法确认 Hyper-V 状态'); },
    action: { get label() { return t('启用'); }, cls: '', disabled: true, op: 'none' }
  }
];

function disabledEnableHyperVAction() {
  return { get label() { return t('启用'); }, cls: '', disabled: true, op: 'none' };
}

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
        return { key: 'unsupported', status: 'fail', infoText: sanitizeEnvDiagnosticText(unsupportedReason), action: disabledEnableHyperVAction() };
      }
      return getHyperVServiceStateMeta('inactive');
    }
    if (hvState && hvState !== 'passed') {
      return { key: 'unknown', status: 'fail', infoText: sanitizeEnvDiagnosticText(hvCheck?.message ?? hvCheck?.Message), action: disabledEnableHyperVAction() };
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
            ? tf('未在 {0} 找到 Hyper-V 管理服务文件，请修复 Hyper-V 组件', imgPath)
            : t('未找到 Hyper-V 管理服务文件，请修复 Hyper-V 组件'),
          action: disabledEnableHyperVAction()
        };
      }
      if (vmmsKind === 'notfound' || vmmsKind === 'not_found') return getHyperVServiceStateMeta('vmms-missing');
      return { key: 'unknown', status: 'fail', infoText: sanitizeEnvDiagnosticText(vmmsCheck?.message ?? vmmsCheck?.Message), action: disabledEnableHyperVAction() };
    }
    if (vmmsState && vmmsState !== 'passed') {
      return { key: 'unknown', status: 'fail', infoText: sanitizeEnvDiagnosticText(vmmsCheck?.message ?? vmmsCheck?.Message), action: disabledEnableHyperVAction() };
    }
    const wmiKind = normState(wmiCheck?.diagnosticKind ?? wmiCheck?.DiagnosticKind);
    if (wmiKind === 'timeout' || wmiKind === 'accessdenied' || wmiKind === 'access_denied') {
      return { key: 'wmi-error', status: 'fail', infoText: sanitizeEnvDiagnosticText(wmiCheck?.message ?? wmiCheck?.Message), action: disabledEnableHyperVAction() };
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
    const norm = status === true || status === 'ok' ? 'ok' : status === 'warn' ? 'warn' : 'fail';
    const iconCls = norm === 'ok' ? 'is-ok' : norm === 'warn' ? 'is-warn' : 'is-fail';
    const iconHtml =
      norm === 'warn'
        ? `<span class="host-platform-status-icon ${iconCls}" aria-hidden="true"><span class="fi-warn-circle"><span class="fi fi-warn-circle-bg">&#xF136;</span><span class="fi fi-warn-circle-fg">&#xF13C;</span></span></span>`
        : `<span class="fi host-platform-status-icon ${iconCls}">${
            norm === 'ok' ? '&#xEC61;' : '&#xEB90;'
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
  const hvMeta = resolveHyperVRowFromState();
  const isArm64 = /arm64/i.test(String(HOST_SYS.arch || ''));
  const cpuVirtInfo = hostState.cpuVirtOk
    ? t('硬件虚拟化已启用')
    : t('未检测到硬件虚拟化支持。请在 BIOS 或 UEFI 中启用虚拟化。如果宿主机本身是虚拟机，请启用嵌套虚拟化。');
  const gpuPvInfo = hostState.gpuPvOk
    ? t('GPU-PV 需要 Windows 10 1803 (Build 17134) 及以上版本')
    : t('当前系统版本低于 GPU-PV 所需的 Windows 10 1803 (Build 17134)');
  const iommuReason = hostState.iommuOk ? 'Ready' : (hostState.iommuReason || 'NotPresentOrDisabledInFirmware');
  const iommuInfo = hostState.iommuOk || iommuReason === 'Ready'
    ? (isArm64 ? t('硬件 SMMU 已启用') : t('硬件 IOMMU 已启用'))
    : ({
        DisabledByPolicy: t('当前引导配置已禁用 IOMMU，请检查 hypervisoriommupolicy 设置'),
        InterruptRemappingUnsupported: t('芯片组不支持中断重映射，无法用于 PCIe 直通'),
        DmaRemappingUnsupported: t('芯片组不支持 DMA 重映射，无法用于 PCIe 直通'),
        FirmwareTableError: t('固件 IOMMU 表存在错误，请尝试更新主板 BIOS'),
        DisabledByErrata: t('芯片组存在已知硬件勘误，IOMMU 已被 Hyper-V 预防性禁用')
      }[iommuReason] || (isArm64
        ? t('未检测到硬件 SMMU，请在宿主机固件中启用 SMMU')
        : t('未检测到硬件 IOMMU，请在 BIOS 或 UEFI 中启用 VT-d 或 AMD-Vi')));
  const enabled = ['EnabledViaRegistry', 'EnabledViaBcd'].includes(hostState.iovState);
  const pendingEnable = enabled && (hostState.iovPending === true || hostState.iovPending === 'enable');
  const pendingDisable = hostState.iovState === 'Disabled' && hostState.iovPending === 'disable';
  const iovStatus = hostState.iovError ? 'fail'
    : (pendingEnable || pendingDisable) ? 'warn'
      : enabled || hostState.iovState === 'NativeServer';
  const iovInfo = hostState.iovError
    || (pendingEnable ? t('已配置启用，重启宿主机后生效')
      : pendingDisable ? t('已配置禁用，重启宿主机后生效')
        : ({
            NativeServer: t('Windows Server 原生支持'),
            EnabledViaRegistry: t('已通过注册表启用'),
            EnabledViaBcd: t('已通过启动项启用'),
            Disabled: t('未启用，可在“设置 → 高级”中启用'),
            Unsupported: t('当前系统版本或架构不支持')
          }[hostState.iovState] || t('无法读取系统直通策略')));
  const hvAction = hvMeta.action || disabledEnableHyperVAction();
  const hypervActionHtml = `<button type="button" class="winui-btn ${hvAction.cls || ''}" id="hostToggleHyperVBtn"${hvAction.disabled ? ' disabled' : ''} style="flex-shrink:0;padding:0 14px;">${esc(hvAction.label)}</button>`;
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
        ${statusRowHtml(hostState.iommuOk, isArm64 ? 'SMMU' : 'IOMMU', {
          infoText: iommuInfo
        })}
        ${statusRowHtml(iovStatus, t('系统直通策略'), { infoText: iovInfo })}
      </div>
    </div>
  `;
}

// ============================================================================
// Tab 4: 设置 (Left Subnav + Single-Row WinUI Settings Cards)
// ============================================================================
function policySwitchCardHtml(key, title, desc, { disabled = false, disabledReason = '', reasonTone = 'action', checkedOverride = undefined, keepLabelEnabled = false } = {}) {
  const rawVal = checkedOverride !== undefined ? checkedOverride : hostState.draft[key];
  const isUnknown = rawVal === null;
  const isDisabled = Boolean(disabled) || isUnknown || Boolean(hostState.policyBusy);
  const on = rawVal === true;
  return `
    <div class="isa-card uniform-1row ${isDisabled && !keepLabelEnabled ? 'is-disabled' : ''}">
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
    { key: 'general', label: t('常规'), glyph: '&#xE9E9;' },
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
        ${policySwitchCardHtml('enhancedSession', t('允许增强会话模式'), '')}
        <div class="isa-card uniform-1row">
          <div class="isa-card-row">
            ${labelHtml(t('动态 MAC 地址范围'), t('设置虚拟机使用动态 MAC 地址时的分配范围。局域网内有多台 Hyper-V 宿主机时，建议错开号段避免地址冲突。'))}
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
    const running = SCHEDULER_OPTIONS.find(o => o.value.toLowerCase() === hostState.runningScheduler?.toLowerCase());
    const saved = SCHEDULER_OPTIONS.find(o => o.value.toLowerCase() === hostState.saved.scheduler?.toLowerCase());
    const schedDesc = running && saved && running !== saved
      ? tf('当前使用{0}，重启宿主机后将使用{1}', running.fullLabel, saved.fullLabel)
      : t('根据工作负载选择合适的调度器类型');
    const schedGuides = [
      {
        value: 'Classic',
        title: t('经典调度器'),
        isAuto: false,
        points: [
          t('由 Hypervisor 调度'),
          t('按逻辑核心调度，性能优先'),
          t('支持预留、限制与权重'),
          t('适合进阶用户')
        ]
      },
      {
        value: 'Core',
        title: t('核心调度器'),
        isAuto: false,
        points: [
          t('由 Hypervisor 调度'),
          t('按物理核心调度，隔离优先'),
          t('支持预留、限制与权重'),
          t('适合多租户')
        ]
      },
      {
        value: 'Root',
        title: t('根调度器'),
        isAuto: true,
        points: [
          t('由系统内核调度'),
          t('按负载动态调度，能效优先'),
          t('不支持预留、限制与权重'),
          t('适合普通用户')
        ]
      }
    ];
    const schedGuideHtml = schedGuides
      .map((g) => {
        const tilesHtml = [0, 1, 2, 3]
          .map(
            (core) => `
            <span class="cpu-affinity-tile is-demo selected${g.value === 'Core' && core >= 2 ? ' second-core' : ''}" aria-hidden="true">
              <span class="cpu-affinity-num">${core}</span>
            </span>
          `
          )
          .join('');
        const pointsHtml = g.points
          .map(
            (point) => `
            <span class="host-sched-guide-point" role="listitem">
              <span class="host-sched-guide-dot" aria-hidden="true"></span>
              <span class="host-sched-guide-text">${esc(point)}</span>
            </span>
          `
          )
          .join('');
        const active = hostState.draft.scheduler === g.value;
        return `
        <button type="button" class="host-sched-guide-item ${active ? 'is-active' : ''}"
          data-host-sched="${g.value}" aria-pressed="${active}" ${isBusy ? 'disabled' : ''}>
          <span class="host-sched-guide-title">${esc(g.title)}</span>
          <span class="host-sched-demo-wrap ${g.isAuto ? 'is-auto' : ''}" aria-hidden="true">
            <span class="host-sched-demo-grid">${tilesHtml}</span>
            ${g.isAuto ? '<span class="host-sched-bubbles">' + '<span class="energy-bubble"></span>'.repeat(7) + '</span>' : ''}
          </span>
          <span class="host-sched-guide-list" role="list">${pointsHtml}</span>
        </button>
      `;
      })
      .join('');
    contentHtml = `
      <div class="proc-group-stack">
        <div class="isa-card">
          ${labelHtml(t('调度器类型'), schedDesc)}
          <div class="host-sched-guide" role="group" aria-label="${esc(t('调度器类型'))}">${schedGuideHtml}</div>
        </div>
        ${policySwitchCardHtml('numaSpanning', t('允许 NUMA 跨越'), t('开启后允许虚拟机跨物理 NUMA 节点使用 CPU 和内存，关闭可避免跨节点延迟。仅多节点主机生效。'))}
      </div>
    `;
  } else {
    const hagsUnsupported = hostState.hardwareGpuSchedulingSupported === false;
    const hagsDisabled = hagsUnsupported || hostState.hardwareGpuSchedulingSupported === null || hostState.draft.hardwareGpuScheduling === null;
    const hagsReason = hagsUnsupported ? t('仅支持 Windows Build 19041 及以上系统') : '';
    const iovReason = hostState.iovError || (hostState.iovState === 'NativeServer'
      ? t('当前已是 Windows Server，原生支持')
      : hostState.iovState === 'Unsupported' ? t('当前系统版本或架构不支持') : '');
    contentHtml = `
      <div class="proc-group-stack">
        ${policySwitchCardHtml('pciePolicyUnlocked', t('解锁消费级硬件限制'), t('放宽设备分配限制，允许尝试使用未经认证的硬件进行 GPU 分区或设备直通'))}
        ${policySwitchCardHtml('openHclFirmware', t('从文件加载 OpenHCL 固件'), t('允许 Hyper-V 从本地文件加载 OpenHCL 固件'))}
        ${policySwitchCardHtml('iovEnabled', t('系统直通策略'), t('为桌面版 Windows 启用 Hyper-V 底层 IOV 支持以开放 PCIe 设备直通，修改后需重启宿主机生效'), {
          disabled: Boolean(iovReason), disabledReason: iovReason,
          reasonTone: hostState.iovState === 'NativeServer' && !hostState.iovError ? 'idle' : 'hard'
        })}
        ${policySwitchCardHtml('multiPlaneOverlay', t('禁用多平面叠加（MPO）'), t('解决虚拟机分配 GPU 后画面冻结问题，重启后生效'), { disabled: hostState.draft.multiPlaneOverlay === null, checkedOverride: hostState.draft.multiPlaneOverlay === null ? null : !hostState.draft.multiPlaneOverlay })}
        ${policySwitchCardHtml('hardwareGpuScheduling', t('禁用硬件加速 GPU 计划（HAGS）'), t('降低虚拟机分配 GPU 后关机卡死风险，重启后生效'), { disabled: hagsDisabled, disabledReason: hagsReason, reasonTone: 'hard', checkedOverride: hagsDisabled || hostState.draft.hardwareGpuScheduling === null ? null : !hostState.draft.hardwareGpuScheduling })}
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
