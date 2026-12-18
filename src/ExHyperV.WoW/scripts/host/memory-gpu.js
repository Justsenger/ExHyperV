import { t, tf } from '../i18n.js';
import { renderNpuIconSvg } from '../ui-design-data.js';
import {
  HOST_SYS,
  INITIAL_GPUS,
  MOCK_EXTRA_GPUS,
  arrangeHostConsumers,
  esc,
  getHostColor,
  getHostColorOrderMode,
  getHostVmPaletteColor,
  getMockVmName,
  hostState,
  readNullableFloat,
  renderHostSegmentedBarHtml,
  toSelectionSet
} from './state.js';
import { formatStoragePairReading, formatStorageSizeGb } from './storage.js';
import { demoGpuEngines, engineButton } from './gpu-engine-picker.js';

// ============================================================================
// Host Memory Object Model (Step 1: Pure Object Ownership without Diagrams)
// ============================================================================
function getMockMemHardwareSpec(sockets, numaCount, totalThreads) {
  if (sockets === 1 && numaCount === 1) {
    if (totalThreads <= 4) return 'DDR4 2666 MT/s';
    if (totalThreads <= 8) return 'DDR4 3200 MT/s';
    if (totalThreads <= 12) return 'LPDDR5 8448 MT/s';
    if (totalThreads <= 16) return 'DDR5 4800 MT/s';
    if (totalThreads <= 24) return 'DDR5 5600 MT/s';
    if (totalThreads <= 32) return 'DDR5 6000 MT/s';
    if (totalThreads <= 64) return 'DDR5 5200 MT/s';
    return 'DDR5 4800 MT/s';
  }
  return 'DDR5 4800 MT/s';
}

export function buildHostMemoryBreakdown() {
  const hostColor = getHostColor();
  const colorOrder = getHostColorOrderMode();

  if (hostState.isLive) {
    const rawMemNodes = Array.isArray(HOST_SYS.memoryNodes)
      ? HOST_SYS.memoryNodes.filter((n) => {
          const totalMb = readNullableFloat(n?.totalMb ?? n?.TotalMb);
          const totalG = readNullableFloat(n?.totalGb ?? n?.TotalGiB);
          return (totalMb !== null && totalMb > 0) || (totalG !== null && totalG > 0);
        })
      : [];
    const rawSysTotalGb = readNullableFloat(HOST_SYS.memoryGb);
    const hasSingleNode = rawSysTotalGb !== null && rawSysTotalGb > 0;
    const effectiveRawNodes = rawMemNodes.length > 0
      ? rawMemNodes.map((n, idx) => {
          const nodeIdx = Number(n.nodeIndex ?? n.NodeIndex ?? idx);
          const totalG = readNullableFloat(n.totalGb ?? n.TotalGiB) ?? (Number(n.totalMb ?? n.TotalMb ?? 0) / 1024);
          const availG = readNullableFloat(n.availableGb ?? n.AvailableGiB) ?? (readNullableFloat(n.availableMb ?? n.AvailableMb) !== null ? Number(n.availableMb ?? n.AvailableMb) / 1024 : null);
          const usedG = readNullableFloat(n.usedGb ?? n.UsedGiB) ?? (availG !== null ? Math.max(0, totalG - availG) : 0);
          return { nodeIdx, totalGb: totalG, usedGb: usedG };
        })
      : hasSingleNode
        ? [{ nodeIdx: 0, totalGb: rawSysTotalGb, usedGb: Math.max(0, readNullableFloat(HOST_SYS.usedMemoryGb) ?? 0) }]
        : [];

    if (effectiveRawNodes.length === 0) {
      const emptyHost = { key: '__host__', name: t('宿主机'), gb: 0, sharePct: 0, color: hostColor, kind: 'host', modeText: t('系统'), nodeIndices: [] };
      const emptyFree = { key: '__free__', name: t('空闲'), gb: 0, sharePct: 0, color: 'rgba(128, 136, 148, 0.32)', kind: 'free', modeText: t('可用'), nodeIndices: [] };
      return { totalGb: 0, inUseGb: 0, inUsePct: 0, hostGb: 0, vmSumGb: 0, freeGb: 0, nodes: [], vms: [], hostItem: emptyHost, freeItem: emptyFree, orderedItems: [emptyHost, emptyFree] };
    }

    const isMultiNode = effectiveRawNodes.length > 1;
    const validNodeIndices = new Set(effectiveRawNodes.map((n) => n.nodeIdx));
    const defaultNodeIdx = effectiveRawNodes[0].nodeIdx;
    const totalGbAll = Number(effectiveRawNodes.reduce((s, n) => s + n.totalGb, 0).toFixed(1));
    const liveNodeLabel = String(HOST_SYS.memSpec || '').trim() || t('系统内存');

    const liveRunning = [...(hostState.liveVms || []).filter((v) => v.running)]
      .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')));
    const vmsStable = liveRunning.map((vm, slotIdx) => {
      const assignedGb = Number(Math.max(0, Number(vm.memoryGb) || 0).toFixed(1));
      const isDyn = Boolean(vm.memoryRaw?.DynamicMemoryEnabled);
      const pressureRaw = vm.memoryRaw?.CurrentPressure ?? vm.pressurePct;
      const pressurePct = Number.isFinite(Number(pressureRaw)) && Number(pressureRaw) > 0
        ? Math.round(Number(pressureRaw))
        : null;
      const smartPagingMb = Number(vm.memoryRaw?.SmartPagingWorkingSetSize) || 0;
      const remoteMb = Number(vm.remoteMb) || 0;
      const rawPerNode = Array.isArray(vm.memoryNodes) && vm.memoryNodes.length > 0 ? vm.memoryNodes : null;
      const nodeAllocs = rawPerNode
        ? rawPerNode
            .map((a) => ({
              nodeIdx: validNodeIndices.has(Number(a.nodeIndex ?? a.NodeIndex)) ? Number(a.nodeIndex ?? a.NodeIndex) : defaultNodeIdx,
              gb: Number(Math.max(0, readNullableFloat(a.gb ?? a.assignedGb) ?? (Number(a.mb ?? a.assignedMb ?? 0) / 1024)).toFixed(1))
            }))
            .filter((a) => a.gb > 0)
        : assignedGb > 0
          ? [{ nodeIdx: defaultNodeIdx, gb: assignedGb }]
          : [];
      return {
        key: `vm:${vm.name}`,
        name: vm.name,
        slotIdx,
        kind: 'vm',
        color: getHostVmPaletteColor(slotIdx),
        modeText: vm.memoryRaw ? (isDyn ? t('动态') : t('固定')) : t('已分配'),
        gb: assignedGb,
        pressurePct,
        smartPagingMb,
        remoteMb,
        nodeAllocs,
        nodeIndices: Array.from(new Set(nodeAllocs.map((a) => a.nodeIdx))),
        sharePct: totalGbAll > 0 ? Math.max(assignedGb > 0 ? 1 : 0, Math.round((assignedGb / totalGbAll) * 100)) : 0
      };
    });

    const nodes = effectiveRawNodes.map((rn) => {
      const nodeTotal = Number(Math.max(0.1, rn.totalGb).toFixed(1));
      const nodeInUse = Number(Math.min(nodeTotal, Math.max(0, rn.usedGb)).toFixed(1));
      const nodeFree = Number(Math.max(0, nodeTotal - nodeInUse).toFixed(1));
      const nodeVmItems = vmsStable
        .map((vm) => {
          const sumOnNode = vm.nodeAllocs.filter((a) => a.nodeIdx === rn.nodeIdx).reduce((s, a) => s + a.gb, 0);
          if (sumOnNode <= 0) return null;
          return { ...vm, gb: Number(sumOnNode.toFixed(1)), sharePct: Math.max(1, Math.round((sumOnNode / nodeTotal) * 100)) };
        })
        .filter(Boolean);
      const vmSumOnNode = Number(nodeVmItems.reduce((s, item) => s + item.gb, 0).toFixed(1));
      const hostOnNode = Number(Math.max(0, nodeInUse - vmSumOnNode).toFixed(1));
      const nodeHostItem = {
        key: '__host__',
        name: t('宿主机'),
        gb: hostOnNode,
        sharePct: hostOnNode > 0 ? Math.max(1, Math.round((hostOnNode / nodeTotal) * 100)) : 0,
        color: hostColor,
        kind: 'host',
        modeText: t('系统'),
        nodeIndices: [rn.nodeIdx]
      };
      const nodeFreeItem = {
        key: '__free__',
        name: t('空闲'),
        gb: nodeFree,
        sharePct: nodeFree > 0 ? Math.max(1, Math.round((nodeFree / nodeTotal) * 100)) : 0,
        color: 'rgba(128, 136, 148, 0.32)',
        kind: 'free',
        modeText: t('可用'),
        nodeIndices: [rn.nodeIdx]
      };
      const consumers = arrangeHostConsumers({
        hostItem: hostOnNode > 0 ? nodeHostItem : null,
        vmItems: nodeVmItems,
        valueKey: 'gb',
        colorOrder
      });
      return {
        nodeIdx: rn.nodeIdx,
        label: isMultiNode ? `NUMA ${rn.nodeIdx}` : liveNodeLabel,
        hasRemote: nodeVmItems.some((v) => v.remoteMb > 0),
        totalGb: nodeTotal,
        inUseGb: nodeInUse,
        inUsePct: nodeTotal > 0 ? Math.round((nodeInUse / nodeTotal) * 100) : 0,
        freeGb: nodeFree,
        freePct: nodeFreeItem.sharePct,
        consumers,
        freeItem: nodeFreeItem,
        barItems: nodeFree > 0.01 ? [...consumers, nodeFreeItem] : consumers
      };
    });

    const sortedVms = arrangeHostConsumers({ hostItem: null, vmItems: vmsStable, valueKey: 'gb', colorOrder });
    const inUseGb = Number(nodes.reduce((s, n) => s + n.inUseGb, 0).toFixed(1));
    const freeGb = Number(nodes.reduce((s, n) => s + n.freeGb, 0).toFixed(1));
    const vmSumGb = Number(sortedVms.reduce((s, item) => s + item.gb, 0).toFixed(1));
    const hostGb = Number(nodes.reduce((s, n) => s + (n.consumers.find((c) => c.key === '__host__')?.gb || 0), 0).toFixed(1));
    const hostItem = {
      key: '__host__',
      name: t('宿主机'),
      gb: hostGb,
      sharePct: totalGbAll > 0 && hostGb > 0 ? Math.max(1, Math.round((hostGb / totalGbAll) * 100)) : 0,
      color: hostColor,
      kind: 'host',
      modeText: t('系统'),
      nodeIndices: nodes.map((n) => n.nodeIdx)
    };
    const freeItem = {
      key: '__free__',
      name: t('空闲'),
      gb: freeGb,
      sharePct: totalGbAll > 0 && freeGb > 0 ? Math.max(1, Math.round((freeGb / totalGbAll) * 100)) : 0,
      color: 'rgba(128, 136, 148, 0.32)',
      kind: 'free',
      modeText: t('可用'),
      nodeIndices: nodes.map((n) => n.nodeIdx)
    };
    return {
      totalGb: totalGbAll,
      inUseGb,
      inUsePct: totalGbAll > 0 ? Math.round((inUseGb / totalGbAll) * 100) : 0,
      hostGb,
      vmSumGb,
      freeGb,
      nodes,
      vms: sortedVms,
      hostItem,
      freeItem,
      orderedItems: [hostItem, ...sortedVms, freeItem]
    };
  }

  const numaCount = Math.max(1, Math.min(8, Number(hostState.mockNumaCount) || 1));
  const mockSocketCount = Math.max(1, Math.min(2, Number(hostState.mockSocketCount) || 1));
  const mockThreadCount = Math.max(numaCount, Number(hostState.mockThreads) || HOST_SYS.threads || 12);
  const singleNodeLabel = getMockMemHardwareSpec(mockSocketCount, numaCount, mockThreadCount) || t('系统内存');
  const vmCount = Math.max(1, Number(hostState.mockVmCount) || HOST_SYS.runningVmCount || 2);
  const vmsBase = Array.from({ length: vmCount }, (_, i) => {
    const name = getMockVmName(i);
    const isDynamic = i % 2 === 1;
    const pressurePct = [78, 54, 86, 62, 71, 45][i % 6];
    return {
      key: `vm:${name}`,
      name,
      idx: i,
      slotIdx: i,
      kind: 'vm',
      modeText: isDynamic ? t('动态') : t('固定'),
      pressurePct,
      remoteMb: numaCount >= 2 && i === 2 ? 384 : 0,
      smartPagingMb: i === 3 && vmCount >= 4 ? 128 : 0,
      color: getHostVmPaletteColor(i),
      weight: Math.max(0.45, 1.5 - i * 0.055)
    };
  });

  // Assign each VM to either one local NUMA node or spanning 2 nodes
  const vmTargetsPerVm = vmsBase.map((v) => {
    if (numaCount === 1) return [{ nodeIdx: 0, ratio: 1 }];
    if (v.idx === 0) return [{ nodeIdx: 0, ratio: 1 }];
    if (v.idx === 1) return [{ nodeIdx: 0, ratio: 0.42 }, { nodeIdx: 1, ratio: 0.58 }];
    if (v.idx % 3 === 1) {
      const a = v.idx % numaCount;
      const b = (a + 1) % numaCount;
      return [{ nodeIdx: a, ratio: 0.48 }, { nodeIdx: b, ratio: 0.52 }];
    }
    return [{ nodeIdx: v.idx % numaCount, ratio: 1 }];
  });

  const rawNodes = Array.from({ length: numaCount }, (_, nIdx) => {
    const totalGb = numaCount === 1 ? 15.6 : nIdx === 1 && numaCount === 2 ? 48.0 : 64.0;
    const hostBase = numaCount === 1 ? 6.2 : nIdx === 0 ? Math.min(totalGb * 0.22, 8.2) : Math.min(totalGb * 0.14, 4.4);
    const hostGb = Number(hostBase.toFixed(1));

    const nodeVmSpecs = [];
    vmsBase.forEach((vm, idx) => {
      const hit = vmTargetsPerVm[idx].find((t) => t.nodeIdx === nIdx);
      if (hit) nodeVmSpecs.push({ vm, relWeight: vm.weight * hit.ratio });
    });

    const maxVmBudget = Math.max(0.5, totalGb * 0.86 - hostGb);
    const weightSum = nodeVmSpecs.reduce((s, x) => s + x.relWeight, 0) || 1;
    const targetVmFill = numaCount === 1
      ? Math.min(maxVmBudget, Math.max(3.6, nodeVmSpecs.length * 2.8))
      : Math.min(maxVmBudget, Math.max(totalGb * 0.25, nodeVmSpecs.length * 4.8));

    const vmConsumers = nodeVmSpecs.map(({ vm, relWeight }) => {
      const raw = targetVmFill * (relWeight / weightSum);
      const gb = Number(Math.max(0.4, Math.min(maxVmBudget / Math.max(1, nodeVmSpecs.length * 0.55), raw)).toFixed(1));
      return {
        key: vm.key,
        name: vm.name,
        slotIdx: vm.slotIdx,
        kind: 'vm',
        modeText: vm.modeText,
        pressurePct: vm.pressurePct,
        remoteMb: vm.remoteMb,
        smartPagingMb: vm.smartPagingMb,
        color: vm.color,
        gb,
        sharePct: Math.max(1, Math.round((gb / totalGb) * 100))
      };
    });

    let vmUsed = vmConsumers.reduce((s, c) => s + c.gb, 0);
    if (hostGb + vmUsed > totalGb * 0.92 && vmUsed > 0) {
      const scale = (totalGb * 0.88 - hostGb) / vmUsed;
      vmConsumers.forEach((c) => {
        c.gb = Number(Math.max(0.2, c.gb * scale).toFixed(1));
        c.sharePct = Math.max(1, Math.round((c.gb / totalGb) * 100));
      });
      vmUsed = vmConsumers.reduce((s, c) => s + c.gb, 0);
    }

    const inUseGb = Number((hostGb + vmUsed).toFixed(1));
    const freeGb = Number(Math.max(0.5, totalGb - inUseGb).toFixed(1));
    const inUsePct = Math.max(1, Math.min(99, Math.round((inUseGb / totalGb) * 100)));
    const freePct = Math.max(1, 100 - inUsePct);

    const hostNodeItem = {
      key: '__host__',
      name: t('宿主机'),
      kind: 'host',
      modeText: t('系统'),
      color: hostColor,
      gb: hostGb,
      sharePct: Math.max(1, Math.round((hostGb / totalGb) * 100))
    };
    const freeNodeItem = {
      key: '__free__',
      name: t('空闲'),
      kind: 'free',
      modeText: t('可用'),
      color: 'rgba(128, 136, 148, 0.32)',
      gb: freeGb,
      sharePct: freePct
    };

    const consumers = arrangeHostConsumers({
      hostItem: hostNodeItem,
      vmItems: vmConsumers,
      valueKey: 'gb',
      colorOrder
    });
    return {
      nodeIdx: nIdx,
      label: numaCount > 1 ? `NUMA ${nIdx}` : singleNodeLabel,
      hasRemote: vmConsumers.some((v) => v.remoteMb > 0),
      totalGb,
      inUseGb,
      inUsePct,
      freeGb,
      freePct,
      consumers,
      freeItem: freeNodeItem,
      barItems: [...consumers, freeNodeItem]
    };
  });

  const totalGb = Number(rawNodes.reduce((s, n) => s + n.totalGb, 0).toFixed(1));
  const inUseGb = Number(rawNodes.reduce((s, n) => s + n.inUseGb, 0).toFixed(1));
  const freeGb = Number(rawNodes.reduce((s, n) => s + n.freeGb, 0).toFixed(1));
  const hostGb = Number(rawNodes.reduce((s, n) => s + (n.consumers.find((c) => c.key === '__host__')?.gb || 0), 0).toFixed(1));

  const vmMap = new Map();
  rawNodes.forEach((n) => {
    n.consumers
      .filter((c) => c.kind === 'vm')
      .forEach((c) => {
        const prev = vmMap.get(c.key);
        if (!prev) {
          vmMap.set(c.key, {
            key: c.key,
            name: c.name,
            slotIdx: c.slotIdx,
            kind: 'vm',
            modeText: c.modeText,
            pressurePct: c.pressurePct,
            remoteMb: c.remoteMb || 0,
            smartPagingMb: c.smartPagingMb || 0,
            color: c.color,
            gb: c.gb,
            nodeIndices: [n.nodeIdx]
          });
        } else {
          prev.gb = Number((prev.gb + c.gb).toFixed(1));
          if (!prev.nodeIndices.includes(n.nodeIdx)) prev.nodeIndices.push(n.nodeIdx);
        }
      });
  });
  const sortedVms = arrangeHostConsumers({
    hostItem: null,
    vmItems: Array.from(vmMap.values()),
    valueKey: 'gb',
    colorOrder
  }).map((v) => ({ ...v, sharePct: Math.max(1, Math.round((v.gb / totalGb) * 100)) }));

  const hostItem = {
    key: '__host__',
    name: t('宿主机'),
    gb: hostGb,
    sharePct: Math.max(1, Math.round((hostGb / totalGb) * 100)),
    color: hostColor,
    kind: 'host',
    modeText: t('系统'),
    nodeIndices: rawNodes.map((n) => n.nodeIdx)
  };
  const freeItem = {
    key: '__free__',
    name: t('空闲'),
    gb: freeGb,
    sharePct: Math.max(1, Math.round((freeGb / totalGb) * 100)),
    color: 'rgba(128, 136, 148, 0.32)',
    kind: 'free',
    nodeIndices: rawNodes.map((n) => n.nodeIdx)
  };

  return {
    totalGb,
    inUseGb,
    inUsePct: Math.max(1, Math.round((inUseGb / totalGb) * 100)),
    hostGb,
    freeGb,
    nodes: rawNodes,
    vms: sortedVms,
    hostItem,
    freeItem,
    orderedItems: [hostItem, ...sortedVms, freeItem]
  };
}

function renderHostMemoryLegendSidebar(mem, focusSet, hoveredKey) {
  const selectedSet = new Set(hostState.selectedMemKeys || []);
  const isMultiNuma = (mem.nodes || []).length > 1;
  const hasVms = (mem.vms || []).length > 0;
  const makeChip = (it, extraCls = '') => {
    const isHost = it.key === '__host__';
    const nodeSummary = !isHost && isMultiNuma ? (it.nodeIndices || []).map((idx) => `NUMA ${idx}`).join(', ') : '';
    const extraTip = isHost ? t('系统') : (it.smartPagingMb > 0 ? tf('分页 {0} MB', Math.round(it.smartPagingMb)) : '');
    const tail = [extraTip, nodeSummary].filter(Boolean).join(' / ');
    const tipText = tail
      ? `${it.name} (${formatStorageSizeGb(it.gb)}) / ${tail}`
      : `${it.name} (${formatStorageSizeGb(it.gb)})`;
    return `
      <button type="button"
        class="host-led-chip ${extraCls} ${selectedSet.has(it.key) ? 'is-selected' : ''} ${hoveredKey === it.key ? 'is-hovered' : ''}"
        data-mem-key="${esc(it.key)}"
        title="${esc(tipText)}"
        style="--led-color:${it.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(it.name)}</span>
      </button>
    `;
  };

  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host ${hasVms ? '' : 'is-no-individual'}">
        ${makeChip(mem.hostItem)}
      </div>
      ${hasVms ? `<div class="host-led-legend host-led-vm-scroll">${mem.vms.map((v) => makeChip(v)).join('')}</div>` : ''}
    </div>
  `;
}

export function renderHostMemoryOverview(mem, focusKeys, hoveredKey, hlCls) {
  const focusSet = toSelectionSet(focusKeys);
  const nodeCount = mem.nodes.length;
  const countCls = nodeCount <= 4 ? `is-mem-count-${Math.max(1, nodeCount)}` : 'is-mem-count-many';

  const cardsHtml = nodeCount === 0
    ? `<div class="host-share-card host-mem-node-card is-empty"><div style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">--</div></div>`
    : mem.nodes
    .map((node) => {
      const matchedItems = focusSet ? node.barItems.filter((it) => focusSet.has(it.key)) : [];
      const nodeHasFocus = !focusSet || matchedItems.length > 0;
      const focusedGb = matchedItems.reduce((sum, it) => sum + (it.gb || 0), 0);
      const headReading = formatStoragePairReading(focusSet ? focusedGb : node.inUseGb, node.totalGb);

      const poolTipJson = JSON.stringify({
        kind: 'pool',
        title: node.label,
        sub: formatStoragePairReading(node.inUseGb, node.totalGb),
        slices: [
          ...node.consumers.map((c) => ({
            key: c.key,
            name: c.name,
            value: formatStorageSizeGb(c.gb),
            color: c.color
          })),
          {
            key: '__free__',
            name: t('空闲内存'),
            value: formatStorageSizeGb(node.freeGb),
            color: 'rgba(128, 136, 148, 0.55)',
            divider: true
          }
        ]
      });

      const segmentsHtml = node.barItems
        .map((c) => {
          const isFree = c.kind === 'free';
          const isFocused = !isFree && Boolean(focusSet && focusSet.has(c.key));
          const isDimmed = Boolean(focusSet) && !isFocused;
          const pct = node.totalGb > 0 ? (c.gb / node.totalGb) * 100 : 0;
          const segId = `${node.nodeIdx}:${c.key}`;
          const cls = [
            'host-share-seg',
            isFree ? 'is-free' : '',
            isFocused ? 'is-focused' : '',
            isDimmed ? 'is-dimmed' : ''
          ].filter(Boolean).join(' ');
          const bgStyle = isFree ? '' : `background:${c.color};`;
          const keyAttr = isFree ? '' : ` data-mem-key="${esc(c.key)}"`;
          return `<div class="${cls}"${keyAttr} data-mem-seg="${esc(segId)}" data-mem-tip="${esc(poolTipJson)}" style="width:${Math.max(0.8, pct).toFixed(2)}%;${bgStyle}"></div>`;
        })
        .join('');

      return `
        <div class="host-share-card host-mem-node-card ${nodeHasFocus ? '' : 'is-dimmed'}" data-mem-node="${node.nodeIdx}">
          <div class="host-share-card-head">
            <div class="host-share-card-title-wrap">
              <div class="host-share-icon-box"><span class="fi">&#xEEA0;</span></div>
              <div class="host-share-title-line">
                <span class="host-share-title">${esc(node.label)}</span>
                ${node.hasRemote ? `<span class="vm-badge is-mini"><span class="vm-badge-text">${t('跨节点')}</span></span>` : ''}
              </div>
            </div>
            <div class="host-share-reading-col">
              <span class="host-share-reading">${esc(headReading)}</span>
            </div>
          </div>

          <div class="host-share-bar is-hero">${segmentsHtml}</div>
        </div>
      `;
    })
    .join('');

  return `
    <div class="host-rel-wrap is-legend-right ${hlCls}">
      <div class="host-share-stage is-mem-stage ${countCls}">${cardsHtml}</div>
      ${renderHostMemoryLegendSidebar(mem, focusSet, hoveredKey)}
    </div>
  `;
}

const CPU_PERF_BOLT_PATH = 'M9.5 1.5L3.8 8.8h3.7L6.5 14.5l5.7-7.3H8.5l1-5.7z';

const CPU_EFF_LEAF_PATH = 'M17 8C8 10 5.9 16.17 3.82 21.34l1.89.66.95-2.3c.48.17.98.3 1.34.3C19 20 22 3 22 3c-1 2-8 2.25-13 3.25S2 11.5 2 13.5s1.75 3.75 1.75 3.75C7 8 17 8 17 8z';

export function parseHostSysCpuInfo(rawCpu) {
  const cleaned = String(rawCpu || '').trim();
  const text = !cleaned || cleaned.toUpperCase() === 'N/A' || cleaned === 'Unknown CPU' ? 'CPU' : cleaned;
  const multiMatch = text.match(/^(.*?)\s*(?:×|x)\s*(\d+)$/i);
  if (multiMatch) {
    return {
      baseModel: multiMatch[1].trim() || text,
      socketCount: Math.max(1, Number(multiMatch[2]) || 1),
      displayTitle: text
    };
  }
  return { baseModel: text, socketCount: 1, displayTitle: text };
}

export function getMockCpuHardwareProfile(sockets, numaCount, totalThreads) {
  if (sockets === 1 && numaCount === 1) {
    if (totalThreads <= 4) {
      return { model: 'Intel(R) Core(TM) i3-9100 CPU @ 3.60GHz', hybrid: false, effCount: 0, effFirst: false };
    }
    if (totalThreads <= 8) {
      return { model: 'Intel(R) Core(TM) i7-9700K CPU @ 3.60GHz', hybrid: false, effCount: 0, effFirst: false };
    }
    if (totalThreads <= 12) {
      return { model: 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz', hybrid: true, effCount: 4, effFirst: true };
    }
    if (totalThreads <= 16) {
      return { model: 'Intel(R) Core(TM) i5-13400', hybrid: true, effCount: 4, effFirst: false };
    }
    if (totalThreads <= 24) {
      return { model: 'Intel(R) Core(TM) i7-13700K', hybrid: true, effCount: 8, effFirst: false };
    }
    if (totalThreads <= 32) {
      return { model: 'Intel(R) Core(TM) i9-14900K', hybrid: true, effCount: 16, effFirst: false };
    }
    if (totalThreads <= 64) {
      return { model: 'AMD Ryzen Threadripper 7970X 32-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    }
    return { model: 'AMD EPYC 9554P 64-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  }

  if (sockets === 1) {
    if (totalThreads <= 4) return { model: 'AMD EPYC 4124P 4-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 8) return { model: 'AMD EPYC 7262 8-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 16) return { model: 'AMD EPYC 9124 16-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 32) return { model: 'AMD EPYC 9224 24-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    if (totalThreads <= 64) return { model: 'AMD EPYC 9354P 32-Core Processor', hybrid: false, effCount: 0, effFirst: false };
    return { model: 'AMD EPYC 9554P 64-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  }

  const perSocket = totalThreads / Math.max(1, sockets);
  if (perSocket <= 4) return { model: 'AMD EPYC 4124P 4-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  if (perSocket <= 8) return { model: 'AMD EPYC 7262 8-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  if (perSocket <= 16) return { model: 'AMD EPYC 9124 16-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  if (perSocket <= 32) return { model: 'AMD EPYC 9354 32-Core Processor', hybrid: false, effCount: 0, effFirst: false };
  return { model: 'AMD EPYC 9554 64-Core Processor', hybrid: false, effCount: 0, effFirst: false };
}

export function getCpuCoreTypeMeta(lp, totalThreads, rawType, hwProfile = null) {
  let resolved = null;
  if (rawType === 1 || (typeof rawType === 'string' && /^(performance|p)$/i.test(rawType))) {
    resolved = 'performance';
  } else if (rawType === 2 || (typeof rawType === 'string' && /^(efficient|e)$/i.test(rawType))) {
    resolved = 'efficient';
  } else if (rawType === 0 || (typeof rawType === 'string' && rawType.trim().toLowerCase() === 'unknown')) {
    resolved = 'unknown';
  } else if (rawType == null && hwProfile?.hybrid && hwProfile.effCount > 0 && hwProfile.effCount < totalThreads) {
    const isEffLp = hwProfile.effFirst
      ? lp < hwProfile.effCount
      : lp >= totalThreads - hwProfile.effCount;
    resolved = isEffLp ? 'efficient' : 'performance';
  } else {
    resolved = 'unknown';
  }

  if (resolved === 'unknown') {
    return { isEff: false, label: '', badgeHtml: '' };
  }

  const isEff = resolved === 'efficient';
  const vb = isEff ? 24 : 16;
  const path = isEff ? CPU_EFF_LEAF_PATH : CPU_PERF_BOLT_PATH;
  const color = isEff ? '#6CCB5F' : '#FAA146';
  return {
    isEff,
    label: isEff ? t('能效核') : t('性能核'),
    badgeHtml: `<svg class="host-led-core-badge" viewBox="0 0 ${vb} ${vb}" aria-hidden="true"><path d="${path}" fill="${color}"/></svg>`
  };
}

// ============================================================================
// Host GPU Overview (3 Redesign Candidates + Legacy Comparison)
// ============================================================================
function parseGpuVramGb(vramStr) {
  const m = String(vramStr || '').trim().match(/^([\d.]+)\s*(TB|GB|MB)$/i);
  if (!m) return 0;
  const v = parseFloat(m[1]) || 0;
  const u = m[2].toUpperCase();
  if (u === 'TB') return v * 1024;
  if (u === 'MB') return v / 1024;
  return v;
}

export function normalizeMockGpuCount(raw, fallback = 4) {
  if (raw === '' || raw === null || raw === undefined) return fallback;
  const n = Number(raw);
  if (!Number.isFinite(n)) return fallback;
  return Math.max(0, Math.min(16, Math.round(n)));
}

function isHostNpuDevice(gpu) {
  return String(gpu?.deviceKind || '').toLowerCase() === 'npu';
}

function sortHostGpusBeforeNpus(list) {
  return [...list].sort((a, b) => (isHostNpuDevice(a) ? 1 : 0) - (isHostNpuDevice(b) ? 1 : 0));
}

function getEffectiveHostGpus() {
  if (hostState.isLive) return sortHostGpusBeforeNpus(Array.isArray(hostState.gpus) ? hostState.gpus : []);
  const base = Array.isArray(hostState.gpus) && hostState.gpus.length ? hostState.gpus : INITIAL_GPUS;
  const targetCount = normalizeMockGpuCount(hostState.mockGpuCount, 4);
  if (targetCount === 0) return [];
  const basePool = [...base, ...MOCK_EXTRA_GPUS.map((g) => structuredClone(g))];
  if (targetCount <= basePool.length) {
    return sortHostGpusBeforeNpus(basePool.slice(0, targetCount));
  }
  const extras = [];
  for (let idx = basePool.length; idx < targetCount; idx++) {
    const tpl = MOCK_EXTRA_GPUS[(idx - basePool.length) % MOCK_EXTRA_GPUS.length];
    const clone = structuredClone(tpl);
    clone.id = `gpu-${idx}`;
    clone.instanceId = `${String(tpl.instanceId || `PCI\\GPU\\${idx}`).replace(/\\\d+$/, '')}\\${idx}`;
    const offset = ((idx % 4) + 1) * 2 * (idx % 2 === 0 ? 1 : -1);
    const shift = (arr, fallback) => (arr || fallback).map((v) => Math.max(0, Math.min(100, v + offset)));
    clone.pct = Math.max(4, Math.min(92, (tpl.pct || 20) + offset));
    clone.pts3d = shift(tpl.pts3d, [12, 16, 18, 15, 19, 16]);
    clone.ptsCopy = shift(tpl.ptsCopy, [3, 4, 5, 4, 5, 4]);
    clone.ptsEnc = shift(tpl.ptsEnc, [0, 0, 0, 0, 0, 0]);
    clone.ptsDec = shift(tpl.ptsDec, [4, 5, 6, 5, 6, 5]);
    extras.push(clone);
  }
  return sortHostGpusBeforeNpus([...basePool, ...extras]);
}

export function buildHostGpuBreakdown(deviceKind = 'gpu') {
  const isNpuView = deviceKind === 'npu';
  const allGpus = getEffectiveHostGpus();
  const gpus = allGpus.filter((g) => (isNpuView ? isHostNpuDevice(g) : !isHostNpuDevice(g)));
  const multiGpu = gpus.length > 1;
  const singleGpu = allGpus.length <= 1;
  const hostColor = getHostColor();
  const colorOrder = getHostColorOrderMode();

  const gpuOnlyTotal = gpus.filter((g) => !isHostNpuDevice(g)).length;
  const npuOnlyTotal = gpus.filter((g) => isHostNpuDevice(g)).length;
  const resolveCardBadgeLabel = (gpu, list, idx) => {
    const isNpu = isHostNpuDevice(gpu);
    const sameKindPrior = list.slice(0, idx).filter((x) => isHostNpuDevice(x) === isNpu).length;
    if (isNpu) return npuOnlyTotal > 1 ? `NPU ${sameKindPrior}` : 'NPU';
    return gpuOnlyTotal > 1 ? `GPU ${sameKindPrior}` : 'GPU';
  };

  if (hostState.isLive) {
    const readGpuEnginePct = (gpu, engineKey, ptsArr, fallbackVal = null) => {
      if (gpu.hasCounterSample === false) return null;
      const engSource = gpu.engines;
      if (engSource && typeof engSource === 'object' && !Array.isArray(engSource)) {
        const direct = engSource[engineKey] ?? (engineKey === 'd3' ? engSource.compute : undefined);
        if (direct !== undefined) {
          return readNullableFloat(typeof direct === 'object' && direct !== null ? (direct.total ?? direct.value ?? direct.usagePercent) : direct);
        }
      } else if (Array.isArray(engSource)) {
        const match = engSource.find((item) => {
          const k = String(item?.id ?? item?.key ?? item?.kind ?? '').toLowerCase();
          return k === engineKey || (engineKey === 'd3' && (k === '3d' || k === 'compute'));
        });
        if (match) {
          return readNullableFloat(match.total ?? match.value ?? match.usagePercent);
        }
      }
      if (Array.isArray(ptsArr) && ptsArr.length > 0) {
        const last = readNullableFloat(ptsArr.at(-1));
        if (last !== null) return last;
      }
      return readNullableFloat(fallbackVal);
    };

    const runningVms = [...(hostState.liveVms || []).filter((v) => v.running)]
      .sort((a, b) => String(a.name || '').localeCompare(String(b.name || '')));
    const vmSlotByName = new Map(runningVms.map((v, i) => [v.name, i]));
    const cards = gpus.map((gpu, gpuIdx) => {
      const isNpu = isHostNpuDevice(gpu);
      const badgeLabel = resolveCardBadgeLabel(gpu, gpus, gpuIdx);
      const totalD3 = readGpuEnginePct(gpu, 'd3', gpu.pts3d, gpu.pct);
      const totalCopy = isNpu ? null : readGpuEnginePct(gpu, 'copy', gpu.ptsCopy, null);
      const totalEnc = isNpu ? null : readGpuEnginePct(gpu, 'enc', gpu.ptsEnc, null);
      const totalDec = isNpu ? null : readGpuEnginePct(gpu, 'dec', gpu.ptsDec, null);

      const toGiB = (bytes) => {
        const num = readNullableFloat(bytes);
        return num !== null ? num / 1073741824 : null;
      };
      const sharedTotalGb =
        readNullableFloat(gpu.sharedTotalGb) ??
        toGiB(gpu.sharedVramBytes) ??
        toGiB(gpu.sharedMemoryBytes) ??
        toGiB(gpu.sharedSystemMemoryBytes);
      const explicitDedicatedTotalGb =
        readNullableFloat(gpu.dedicatedTotalGb) ??
        toGiB(gpu.vramBytes) ??
        toGiB(gpu.dedicatedMemoryBytes) ??
        toGiB(gpu.memoryBytes);
      const dedicatedTotalGb =
        explicitDedicatedTotalGb ??
        (sharedTotalGb !== null || gpu.isUma === true
          ? 0
          : (readNullableFloat(gpu.vramTotalGb) ?? (gpu.vram ? parseGpuVramGb(gpu.vram) : 0)));
      const isUmaGpu = isNpu || !(dedicatedTotalGb > 0.5);
      const vramTotalGb = isUmaGpu
        ? (sharedTotalGb !== null && sharedTotalGb > 0
            ? sharedTotalGb
            : (readNullableFloat(gpu.vramTotalGb) ?? (dedicatedTotalGb > 0.01 ? dedicatedTotalGb : 0)))
        : (dedicatedTotalGb || 0);
      const liveVramUsed = isUmaGpu
        ? readNullableFloat(gpu.sharedUsedGb ?? gpu.sharedVramUsedGb ?? gpu.vramUsedGb)
        : readNullableFloat(gpu.dedicatedUsedGb ?? gpu.vramUsedGb);

      const assignedList = Array.isArray(gpu.assignedVms) ? gpu.assignedVms : [];
      const vmConsumers = [];
      let vmD3Sum = 0;
      let vmCopySum = 0;
      let vmEncSum = 0;
      let vmDecSum = 0;
      let vmVramSum = 0;

      const normHostGpuKey = (raw) => {
        let s = String(raw || '').trim().toUpperCase();
        if (s.startsWith('\\\\?\\')) s = s.slice(4);
        const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
        if (brace >= 0) s = s.slice(0, brace);
        return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
      };
      const thisGpuKey = normHostGpuKey(gpu.instanceId || gpu.id);

      assignedList.forEach((vmName, idx) => {
        const v = runningVms.find((x) => x.name === vmName);
        if (!v) return;
        const slotIdx = vmSlotByName.has(vmName) ? vmSlotByName.get(vmName) : idx;
        const tel = v.telemetry || {};
        const perAdapter = thisGpuKey && tel.gpuByDevice ? tel.gpuByDevice[thisGpuKey] : null;
        const vmAssignedGpuCount = Array.isArray(v.gpuAssignments)
          ? v.gpuAssignments.length
          : (tel.gpuByDevice ? Object.keys(tel.gpuByDevice).length : 1);
        const allowAggregateFallback = !tel.gpuByDevice && vmAssignedGpuCount <= 1;
        const d3 = perAdapter
          ? Math.max(0, readNullableFloat(isNpu ? perAdapter.compute : perAdapter.d3) ?? 0)
          : (allowAggregateFallback ? Math.max(0, readNullableFloat(isNpu ? tel.gpuComputePct : tel.gpu3dPct) ?? 0) : 0);
        const copy = isNpu ? 0 : (perAdapter
          ? Math.max(0, readNullableFloat(perAdapter.copy) ?? 0)
          : (allowAggregateFallback ? Math.max(0, readNullableFloat(tel.gpuCopyPct) ?? 0) : 0));
        const enc = isNpu ? 0 : (perAdapter
          ? Math.max(0, readNullableFloat(perAdapter.enc) ?? 0)
          : (allowAggregateFallback ? Math.max(0, readNullableFloat(tel.gpuEncPct) ?? 0) : 0));
        const dec = isNpu ? 0 : (perAdapter
          ? Math.max(0, readNullableFloat(perAdapter.dec) ?? 0)
          : (allowAggregateFallback ? Math.max(0, readNullableFloat(tel.gpuDecPct) ?? 0) : 0));
        const rawVmVram = perAdapter
          ? readNullableFloat(gpu.vmVramByName?.[vmName] ?? (isUmaGpu ? perAdapter.sharedGb : perAdapter.dedicatedGb))
          : (allowAggregateFallback
              ? (isUmaGpu
                  ? readNullableFloat(gpu.vmVramByName?.[vmName] ?? tel.gpuSharedUsedGb ?? v.gpuSharedUsedGb ?? tel.gpuVramUsedGb)
                  : readNullableFloat(gpu.vmVramByName?.[vmName] ?? tel.gpuVramUsedGb ?? tel.gpuDedicatedUsedGb ?? v.gpuVramUsedGb))
              : readNullableFloat(gpu.vmVramByName?.[vmName]));
        const vmVramGb = Math.max(0, rawVmVram ?? 0);
        vmD3Sum += d3;
        vmCopySum += copy;
        vmEncSum += enc;
        vmDecSum += dec;
        vmVramSum += vmVramGb;
        vmConsumers.push({
          key: `vm:${vmName}`,
          name: vmName,
          slotIdx,
          kind: 'vm',
          roleTag: isNpu ? t('NPU-PV 分区') : t('GPU-PV 分区'),
          shortRole: isNpu ? 'NPU-PV' : 'GPU-PV',
          color: getHostVmPaletteColor(slotIdx),
          engines: { d3, copy, enc, dec },
          vramGb: vmVramGb,
          peakPct: Math.max(d3, copy, enc, dec),
          active: true
        });
      });

      const attributable = singleGpu || assignedList.length === 0 || (vmD3Sum + vmCopySum + vmEncSum + vmDecSum > 0) || vmVramSum > 0;
      const hostEngines = {
        d3: totalD3 !== null ? Math.max(0, totalD3 - vmD3Sum) : 0,
        copy: totalCopy !== null ? Math.max(0, totalCopy - vmCopySum) : 0,
        enc: totalEnc !== null ? Math.max(0, totalEnc - vmEncSum) : 0,
        dec: totalDec !== null ? Math.max(0, totalDec - vmDecSum) : 0
      };
      const hostVramGb = liveVramUsed !== null ? Math.max(0, liveVramUsed - vmVramSum) : 0;

      const hostConsumer = {
        key: '__host__',
        name: t('宿主机'),
        kind: 'host',
        roleTag: isNpu ? t('宿主系统与本地 AI 计算') : t('宿主桌面与系统合成'),
        shortRole: isNpu ? t('宿主计算') : t('桌面合成'),
        color: hostColor,
        engines: hostEngines,
        vramGb: hostVramGb,
        peakPct: Math.max(hostEngines.d3 || 0, hostEngines.copy || 0, hostEngines.enc || 0, hostEngines.dec || 0),
        active: true
      };
      const consumers = arrangeHostConsumers({
        hostItem: hostConsumer,
        vmItems: vmConsumers,
        valueKey: 'peakPct',
        colorOrder
      });
      const resolvedColorMap = new Map(consumers.map((c) => [c.key, c.color]));

      const resolveEngineTotal = (rawTotal, vmSum) => {
        if (rawTotal === null && vmSum <= 0) return null;
        return Math.min(100, Math.max(rawTotal ?? 0, vmSum));
      };
      const engines = (isNpu
        ? [{ id: 'd3', label: t('计算'), total: resolveEngineTotal(totalD3, vmD3Sum) }]
        : [
            { id: 'd3', label: t('3D 渲染'), total: resolveEngineTotal(totalD3, vmD3Sum) },
            { id: 'copy', label: t('数据复制'), total: resolveEngineTotal(totalCopy, vmCopySum) },
            { id: 'enc', label: t('视频编码'), total: resolveEngineTotal(totalEnc, vmEncSum) },
            { id: 'dec', label: t('视频解码'), total: resolveEngineTotal(totalDec, vmDecSum) }
          ]
      ).map((eng) => {
        const hVal = hostEngines[eng.id] || 0;
        const engVms = vmConsumers
          .filter((c) => (c.engines[eng.id] || 0) > 0)
          .map((c) => ({ key: c.key, name: c.name, slotIdx: c.slotIdx, color: resolvedColorMap.get(c.key) || c.color, val: c.engines[eng.id] || 0 }));
        const engHost = hVal > 0 ? { key: '__host__', name: t('宿主机'), color: hostColor, val: hVal } : null;
        return {
          ...eng,
          slices: arrangeHostConsumers({ hostItem: engHost, vmItems: engVms, valueKey: 'val', colorOrder })
        };
      });

      const validTotals = engines.map((e) => e.total).filter((v) => v !== null && Number.isFinite(v));
      const totalPct = validTotals.length > 0 ? Math.max(...validTotals) : 0;
      const totalWeight = consumers.reduce((s, c) => s + (c.peakPct || 0), 0) || 1;
      const shareBar = consumers.map((c) => ({
        key: c.key,
        name: c.name,
        color: c.color,
        pctOfCard: c.peakPct || 0,
        shareRatio: ((c.peakPct || 0) / totalWeight) * totalPct
      }));

      const vramCard = vramTotalGb > 0.01
        ? {
            label: isNpu ? t('共享内存') : isUmaGpu ? t('共享显存') : t('专用显存'),
            isUma: isUmaGpu,
            totalGb: vramTotalGb,
            usedGb: liveVramUsed !== null ? Number(Math.min(vramTotalGb, Math.max(0, liveVramUsed)).toFixed(2)) : null,
            slices: liveVramUsed !== null
              ? consumers
                  .filter((c) => (c.vramGb || 0) > 0.001)
                  .map((c) => ({
                    key: c.key,
                    name: c.name,
                    color: c.color,
                    val: Number((((c.vramGb || 0) / vramTotalGb) * 100).toFixed(2)),
                    vramGb: c.vramGb
                  }))
              : []
          }
        : null;

      return { gpuIdx, isNpu, badgeLabel, gpu, totalPct, attributable, consumers, engines, shareBar, vramCard };
    });

    const hostItem = {
      key: '__host__',
      name: t('宿主机'),
      color: hostColor,
      peakPct: cards.length > 0 ? cards.reduce((m, c) => Math.max(m, c.consumers.find((x) => x.key === '__host__')?.peakPct || 0), 0) : 0,
      vramGb: Number(cards.reduce((s, c) => s + (c.consumers.find((x) => x.key === '__host__')?.vramGb || 0), 0).toFixed(2)),
      gpuIndices: cards.map((c) => c.gpuIdx)
    };
    const vmByKey = new Map();
    cards.forEach((c) => {
      c.consumers
        .filter((x) => x.kind === 'vm')
        .forEach((x) => {
          const prev = vmByKey.get(x.key);
          if (!prev) {
            vmByKey.set(x.key, {
              key: x.key,
              name: x.name,
              slotIdx: x.slotIdx,
              color: x.color,
              peakPct: x.peakPct ?? 0,
              vramGb: x.vramGb || 0,
              gpuIndices: [c.gpuIdx]
            });
          } else {
            prev.peakPct = Math.max(prev.peakPct, x.peakPct ?? 0);
            prev.vramGb = Number(((prev.vramGb || 0) + (x.vramGb || 0)).toFixed(2));
            if (!prev.gpuIndices.includes(c.gpuIdx)) prev.gpuIndices.push(c.gpuIdx);
          }
        });
    });
    const vmItems = arrangeHostConsumers({
      hostItem: null,
      vmItems: Array.from(vmByKey.values()),
      valueKey: 'peakPct',
      colorOrder
    });
    const activeIdx = Math.min(cards.length - 1, Math.max(0, Number(hostState.selectedGpuIdx) || 0));
    const activeCard = cards[activeIdx] || cards[0];
    return { deviceKind: isNpuView ? 'npu' : 'gpu', cards, activeCard, multiGpu, hostItem, vmItems, orderedItems: [hostItem, ...vmItems] };
  }

  const vmCount = Math.max(1, Number(hostState.mockVmCount) || HOST_SYS.runningVmCount || 2);
  const vms = Array.from({ length: vmCount }, (_, i) => {
    const name = getMockVmName(i);
    return {
      key: `vm:${name}`,
      name,
      slotIdx: i,
      color: getHostVmPaletteColor(i)
    };
  });

  const cards = gpus.map((gpu, gpuIdx) => {
    const isNpu = isHostNpuDevice(gpu);
    const badgeLabel = resolveCardBadgeLabel(gpu, gpus, gpuIdx);
    const baseD3 = Math.round(gpu.pts3d?.at(-1) ?? gpu.pct ?? 14);
    const baseCopy = Math.round(gpu.ptsCopy?.at(-1) ?? 4);
    const baseEnc = Math.round(gpu.ptsEnc?.at(-1) ?? 2);
    const baseDec = Math.round(gpu.ptsDec?.at(-1) ?? 8);

    const assignedNames = Array.isArray(gpu.assignedVms) ? gpu.assignedVms : [];
    const matched = assignedNames.length ? vms.filter((vm) => assignedNames.includes(vm.name)) : [];
    const extraPool = vms.slice(2).filter((_, exIdx) => exIdx % Math.max(1, gpus.length) === gpuIdx);
    const activePool = [...matched, ...extraPool];
    if (!activePool.length && gpu.partitionable && vms.length) {
      activePool.push(vms[gpuIdx % vms.length]);
    }

    const hostEngines = gpu.mockHost || { d3: 4, copy: 1, enc: 0, dec: 1 };
    const hostConsumer = {
      key: '__host__',
      name: t('宿主机'),
      kind: 'host',
      roleTag: t('宿主桌面与系统合成'),
      shortRole: t('桌面合成'),
      color: hostColor,
      engines: hostEngines,
      peakPct: Math.max(hostEngines.d3 || 0, hostEngines.copy || 0, hostEngines.enc || 0, hostEngines.dec || 0),
      active: true
    };
    const rawVmConsumers = [];

    if (gpu.partitionable) {
      activePool.forEach((vm, idx) => {
        const profile = Array.isArray(gpu.mockVmProfiles) && gpu.mockVmProfiles[idx];
        const d3 = profile ? profile.d3 : (idx === 0 ? 6 : idx === 1 ? 4 : Math.max(1, 3 - (idx % 3)));
        const copy = profile ? profile.copy : (idx === 0 ? 2 : idx === 1 ? 1 : (idx % 2 === 0 ? 1 : 0));
        const enc = profile ? profile.enc : (idx === 0 ? 2 : 0);
        const dec = profile ? profile.dec : (idx === 0 ? 2 : idx === 1 ? 5 : (idx % 2 === 1 ? 2 : 0));
        rawVmConsumers.push({
          key: vm.key,
          name: vm.name,
          slotIdx: vm.slotIdx,
          kind: 'vm',
          roleTag: t('GPU-PV 分区'),
          shortRole: 'GPU-PV',
          color: vm.color,
          engines: { d3, copy, enc, dec },
          peakPct: Math.max(d3, copy, enc, dec),
          active: true
        });
      });
    }

    const consumers = arrangeHostConsumers({
      hostItem: hostConsumer,
      vmItems: rawVmConsumers,
      valueKey: 'peakPct',
      colorOrder
    });
    const resolvedColorMap = new Map(consumers.map((c) => [c.key, c.color]));

    const sumOrBase = (prop, fallback) =>
      Math.min(100, consumers.reduce((s, c) => s + (c.engines[prop] || 0), 0) || fallback);

    const engines = (isNpu
      ? [{ id: 'd3', label: t('计算'), total: sumOrBase('d3', baseD3) }]
      : [
          { id: 'd3', label: t('3D 渲染'), total: sumOrBase('d3', baseD3) },
          { id: 'copy', label: t('数据复制'), total: sumOrBase('copy', baseCopy) },
          { id: 'enc', label: t('视频编码'), total: sumOrBase('enc', baseEnc) },
          { id: 'dec', label: t('视频解码'), total: sumOrBase('dec', baseDec) }
        ]
    ).map((eng) => {
      const hVal = hostEngines[eng.id] || 0;
      const engVms = rawVmConsumers
        .filter((c) => (c.engines[eng.id] || 0) > 0)
        .map((c) => ({ key: c.key, name: c.name, slotIdx: c.slotIdx, color: resolvedColorMap.get(c.key) || c.color, val: c.engines[eng.id] || 0 }));
      const engHost = hVal > 0 ? { key: '__host__', name: t('宿主机'), color: hostColor, val: hVal } : null;
      return {
        ...eng,
        slices: arrangeHostConsumers({ hostItem: engHost, vmItems: engVms, valueKey: 'val', colorOrder })
      };
    });

    const picker = isNpu ? null : demoGpuEngines(gpu, engines, hostState.gpuEngineSlots[gpuIdx]);
    const totalPct = picker?.peak ?? Math.max(...engines.map((e) => e.total), 0);
    const totalWeight = consumers.reduce((s, c) => s + (c.peakPct || 0), 0) || 1;
    const shareBar = consumers.map((c) => ({
      key: c.key,
      name: c.name,
      color: c.color,
      pctOfCard: c.peakPct || 0,
      shareRatio: ((c.peakPct || 0) / totalWeight) * totalPct
    }));

    const dedicatedTotalGb = gpu.vramBytes != null ? gpu.vramBytes / 1073741824 : parseGpuVramGb(gpu.vram);
    const isUmaGpu = isNpu || dedicatedTotalGb <= 0.5;
    const vramLabel = isNpu ? t('共享内存') : isUmaGpu ? t('共享显存') : t('专用显存');
    const vramTotalGb = isUmaGpu
      ? Number(Math.max(2, (Number(HOST_SYS.memoryGb) || 16) * 0.5).toFixed(1))
      : dedicatedTotalGb;
    const hostBaseFactor = isUmaGpu ? 0.16 : 0.08;
    const hostVramGb = Number(Math.min(vramTotalGb * 0.22, Math.max(0.6, vramTotalGb * hostBaseFactor)).toFixed(1));
    const budgetCap = isUmaGpu ? 0.52 : 0.85;
    const maxVmBudget = Math.max(0.2, vramTotalGb * budgetCap - hostVramGb);
    const vmList = consumers.filter((c) => c.kind === 'vm');
    const vmBaseWeight = isUmaGpu ? 0.08 : 0.14;
    const rawVmVram = vmList.map((c, idx) =>
      Math.max(0.3, vramTotalGb * (vmBaseWeight + Math.min(0.26, (c.peakPct || 6) / 100)) * Math.max(0.45, 1 - idx * 0.08))
    );
    const rawSum = rawVmVram.reduce((s, v) => s + v, 0) || 1;
    const scale = rawSum > maxVmBudget ? maxVmBudget / rawSum : 1;
    const minPerVm = Math.min(0.2, maxVmBudget / Math.max(1, vmList.length));
    let vmIdx = 0;
    consumers.forEach((c) => {
      if (c.kind === 'host') {
        c.vramGb = hostVramGb;
      } else {
        c.vramGb = Number(Math.max(minPerVm, rawVmVram[vmIdx++] * scale).toFixed(1));
      }
    });
    const vramHostSlice = hostVramGb > 0
      ? {
          key: '__host__',
          name: t('宿主机'),
          color: hostColor,
          val: Number(((hostVramGb / vramTotalGb) * 100).toFixed(2)),
          vramGb: hostVramGb
        }
      : null;
    const vramVmSlices = vmList
      .filter((c) => (c.vramGb || 0) > 0)
      .map((c) => ({
        key: c.key,
        name: c.name,
        slotIdx: c.slotIdx,
        color: c.color,
        val: Number((((c.vramGb || 0) / vramTotalGb) * 100).toFixed(2)),
        vramGb: c.vramGb
      }));
    const vramSlices = arrangeHostConsumers({
      hostItem: vramHostSlice,
      vmItems: vramVmSlices,
      valueKey: 'vramGb',
      colorOrder
    });
    const vramUsedGb = Number(Math.min(vramTotalGb, vramSlices.reduce((s, x) => s + (x.vramGb || 0), 0)).toFixed(1));
    const vramCard = { label: vramLabel, isUma: isUmaGpu, totalGb: vramTotalGb, usedGb: vramUsedGb, slices: vramSlices };

    return {
      gpuIdx,
      isNpu,
      badgeLabel,
      gpu,
      totalPct,
      attributable: true,
      consumers,
      engines: picker?.engines ?? engines,
      engineMenu: picker?.menu,
      shareBar,
      vramCard
    };
  });

  const activeCard = cards[0] || null;
  const hostPeakGlobal = cards.reduce((m, c) => Math.max(m, c.consumers.find((x) => x.key === '__host__')?.peakPct || 0), 0);
  const hostItem = {
    key: '__host__',
    name: t('宿主机'),
    color: hostColor,
    peakPct: hostPeakGlobal,
    gpuIndices: cards.map((c) => c.gpuIdx)
  };
  const vmByKey = new Map();
  cards.forEach((c) => {
    c.consumers
      .filter((x) => x.kind === 'vm')
      .forEach((x) => {
        const prev = vmByKey.get(x.key);
        if (!prev) {
          vmByKey.set(x.key, {
            key: x.key,
            name: x.name,
            slotIdx: x.slotIdx,
            color: x.color,
            peakPct: x.peakPct ?? 0,
            gpuIndices: [c.gpuIdx]
          });
        } else {
          prev.peakPct = Math.max(prev.peakPct, x.peakPct ?? 0);
          if (!prev.gpuIndices.includes(c.gpuIdx)) prev.gpuIndices.push(c.gpuIdx);
        }
      });
  });
  const vmItems = arrangeHostConsumers({
    hostItem: null,
    vmItems: Array.from(vmByKey.values()),
    valueKey: 'peakPct',
    colorOrder
  });

  return {
    deviceKind: isNpuView ? 'npu' : 'gpu',
    cards,
    activeCard,
    multiGpu,
    hostItem,
    vmItems,
    orderedItems: [hostItem, ...vmItems]
  };
}

function renderHostGpuLegendSidebar(gpuData, hoveredKey) {
  const selectedSet = new Set(hostState.selectedGpuKeys || []);
  const cardLabelByIdx = new Map(gpuData.cards.map((c) => [c.gpuIdx, c.badgeLabel || `GPU ${c.gpuIdx}`]));
  const hasVms = (gpuData.vmItems || []).length > 0;
  const makeChip = (it) => {
    const gList = (it.gpuIndices || []).map((idx) => cardLabelByIdx.get(idx) || `GPU ${idx}`).join(', ');
    const head = Number.isFinite(it.peakPct) ? `${it.name} (${Number(it.peakPct).toFixed(1)}%)` : it.name;
    const tailParts = [];
    if (it.vramGb > 0) tailParts.push(formatStorageSizeGb(it.vramGb));
    if (gList) tailParts.push(gList);
    const tipText = tailParts.length ? `${head} / ${tailParts.join(' / ')}` : head;
    return `
      <button type="button"
        class="host-led-chip ${selectedSet.has(it.key) ? 'is-selected' : ''} ${hoveredKey === it.key ? 'is-hovered' : ''}"
        data-gpu-key="${esc(it.key)}"
        title="${esc(tipText)}"
        style="--led-color:${it.color};">
        <span class="host-led-swatch"></span>
        <span class="host-led-chip-name">${esc(it.name)}</span>
      </button>
    `;
  };

  return `
    <div class="host-rel-summary-box">
      <div class="host-led-pin-host ${hasVms ? '' : 'is-no-individual'}">
        ${makeChip(gpuData.hostItem)}
      </div>
      ${hasVms ? `<div class="host-led-legend host-led-vm-scroll">${gpuData.vmItems.map((v) => makeChip(v)).join('')}</div>` : ''}
    </div>
  `;
}

function renderHostGpuHeaderHtml(card, isMultiGpu) {
  const iconHtml = card.isNpu ? renderNpuIconSvg(16) : '<span class="fi">&#xF211;</span>';
  const badgeText = card.badgeLabel || (card.isNpu ? (isMultiGpu ? `NPU ${card.gpuIdx}` : 'NPU') : (isMultiGpu ? `GPU ${card.gpuIdx}` : 'GPU'));
  const modelName = String(card.gpu.name || '').trim();
  const showIndex = modelName !== String(badgeText || '').trim();
  const titleHtml = showIndex
    ? `<span class="host-gpu-head-idx">${esc(badgeText)}</span><span class="host-gpu-head-model" title="${esc(modelName)}">${esc(modelName)}</span>`
    : `<span class="host-gpu-head-idx host-cpu-single-model" title="${esc(modelName || badgeText)}">${esc(modelName || badgeText)}</span>`;
  return `
    <div class="host-gpu-head">
      <div class="host-gpu-head-left">
        <div class="host-gpu-head-icon">${iconHtml}</div>
        <div class="host-gpu-head-title-row">
          ${titleHtml}
        </div>
      </div>
    </div>
  `;
}

export function renderHostGpuOverview(gpuData, focusKeys, hoveredKey) {
  const focusSet = toSelectionSet(focusKeys);
  const hlCls = `is-hl-${hostState.highlightStyle || 'elevated-card'}`;
  const activeEngKey = null;
  const hasEngSelection = false;
  const isMultiGpu = gpuData.cards.length > 1;

  const isNpuView = gpuData.deviceKind === 'npu';
  if (isNpuView && gpuData.cards.length === 0) {
    return `<div class="dev-gpu-empty" role="status"><span>${esc(t('未检测到 NPU'))}</span></div>`;
  }

  const sectionsHtml = gpuData.cards.length === 0
    ? `
      <section class="host-gpu-section is-empty">
        <div class="host-gpu-empty-text" style="font-size:13px;color:var(--TextFillColorSecondaryBrush);">${esc(t('未找到可用 GPU'))}</div>
      </section>
    `
    : gpuData.cards
    .map((card) => {
      const assignedOnCard = !focusSet || card.consumers.some((c) => focusSet.has(c.key));
      const sectionDimmed = !hasEngSelection && Boolean(focusSet) && !assignedOnCard;

      const vramTileHtml = (() => {
        if (!card.vramCard) return '';
        const vramFullKey = `${card.gpuIdx}:vram`;
        const isVramSel = false;
        const matchedVram = focusSet && card.attributable
          ? card.vramCard.slices.filter((s) => focusSet.has(s.key) && s.vramGb > 0)
          : [];
        const matchedGb = matchedVram.reduce((s, x) => s + (x.vramGb || 0), 0);
        const hasVramSample = card.vramCard.usedGb !== null && card.vramCard.usedGb !== undefined;
        const vramReading = !hasVramSample && !(focusSet && card.attributable && matchedGb > 0)
          ? `-- / ${formatStorageSizeGb(card.vramCard.totalGb)}`
          : formatStoragePairReading(
              focusSet && card.attributable ? matchedGb : card.vramCard.usedGb,
              card.vramCard.totalGb
            );
        const vramFreeGb = hasVramSample
          ? Math.max(0, (card.vramCard.totalGb || 0) - (card.vramCard.usedGb || 0))
          : (card.vramCard.totalGb || 0);
        const vramBarSlices = [
          ...card.vramCard.slices,
          ...(vramFreeGb > 0.01 && card.vramCard.totalGb > 0
            ? [{ key: '__free__', name: t('空闲'), val: (vramFreeGb / card.vramCard.totalGb) * 100, vramGb: vramFreeGb, color: 'rgba(128, 136, 148, 0.35)', isFree: true }]
            : [])
        ];
        const vramBarHtml = renderHostSegmentedBarHtml({
          slices: vramBarSlices,
          focusKeys: card.attributable ? focusSet : null,
          attrName: 'data-gpu-key',
          getKey: (s) => s.key,
          getVal: (s) => s.val
        });
        const isVramHi = hasEngSelection
          ? isVramSel
          : Boolean(focusSet && card.attributable && matchedGb > 0);
        const isVramDim = hasEngSelection
          ? !isVramSel
          : Boolean(focusSet && card.attributable && matchedGb === 0);
        const vramLabel = card.vramCard.label || t('专用显存');
        const vramTipJson = JSON.stringify({
          gpuIdx: card.gpuIdx,
          isMultiGpu,
          id: 'vram',
          label: vramLabel,
          sub: vramReading,
          slices: [
            ...card.vramCard.slices.map((s) => ({
              key: s.key,
              name: s.name,
              value: formatStorageSizeGb(s.vramGb),
              color: s.color
            })),
            ...(vramFreeGb > 0.01
              ? [{ key: '__free__', name: t('空闲'), value: formatStorageSizeGb(vramFreeGb), color: 'rgba(128, 136, 148, 0.55)', divider: true }]
              : [])
          ]
        });
        const vramCls = [
          'host-cpu-bar-tile',
          'host-gpu-eng-card',
          'host-gpu-bar-card',
          isNpuView ? '' : 'is-readout',
          'host-gpu-vram-tile',
          isVramDim ? 'is-dimmed' : '',
          isVramHi ? 'is-highlighted' : '',
          isVramSel ? 'is-core-selected' : ''
        ].filter(Boolean).join(' ');
        return `
          <div class="${vramCls}" data-gpu-eng-card="${esc(vramFullKey)}" data-gpu-tip="${esc(vramTipJson)}" style="--led-color:${matchedVram[0]?.color || getHostColor()};">
            <div class="host-led-tile-head">
              <span class="host-led-lp-wrap">
                <span class="host-led-lp">${esc(vramLabel)}</span>
              </span>
              <span class="host-led-pct">${esc(vramReading)}</span>
            </div>
            ${vramBarHtml}
          </div>
        `;
      })();

      const tilesHtml = card.engines
        .map((eng, slot) => {
          const engFullKey = `${card.gpuIdx}:${slot}:${eng.id}`;
          const isCardSelected = activeEngKey === engFullKey;
          const matchedSlices = focusSet && card.attributable ? eng.slices.filter((s) => focusSet.has(s.key) && s.val > 0) : [];
          const matchedPct = Math.min(100, matchedSlices.reduce((sum, s) => sum + (s.val || 0), 0));
          const displayPct = focusSet && card.attributable ? matchedPct : eng.total;

          const positiveSlices = eng.slices.filter((s) => s.val > 0);
          const idlePct = Math.max(0, 100 - Math.min(100, Number(eng.total) || 0));
          const engBarSlices = [
            ...positiveSlices,
            ...(idlePct > 0.05 ? [{ key: '__free__', name: t('空闲'), val: idlePct, color: 'rgba(128, 136, 148, 0.35)', isFree: true }] : [])
          ];
          const barHtml = renderHostSegmentedBarHtml({
            slices: engBarSlices,
            focusKeys: card.attributable ? focusSet : null,
            attrName: 'data-gpu-key',
            getKey: (s) => s.key,
            getVal: (s) => s.val
          });

          const isTileHighlighted = hasEngSelection
            ? isCardSelected
            : Boolean(focusSet && card.attributable && displayPct > 0);
          const isTileDimmed = hasEngSelection
            ? !isCardSelected
            : Boolean(focusSet && card.attributable && displayPct === 0);

          const tipJson = JSON.stringify({
            gpuIdx: card.gpuIdx,
            isMultiGpu,
            id: eng.id,
            label: eng.label,
            slices: [
              ...positiveSlices.map((s) => ({ key: s.key, name: s.name, pct: Number(s.val).toFixed(1), color: s.color })),
              { key: '__free__', name: t('空闲'), pct: idlePct.toFixed(1), color: 'rgba(128, 136, 148, 0.55)', divider: true }
            ]
          });

          const cls = [
            'host-cpu-bar-tile',
            'host-gpu-eng-card',
            'host-gpu-bar-card',
            isNpuView ? '' : 'is-readout',
            card.engines.length === 1 ? 'host-gpu-full-tile' : '',
            isTileDimmed ? 'is-dimmed' : '',
            isTileHighlighted ? 'is-highlighted' : '',
            isCardSelected ? 'is-core-selected' : ''
          ].filter(Boolean).join(' ');
          const pctText = displayPct !== null && displayPct !== undefined && Number.isFinite(Number(displayPct))
            ? `${Number(displayPct).toFixed(1)}%`
            : '--';

          return `
            <div class="${cls}" data-gpu-eng-card="${esc(engFullKey)}" data-gpu-tip="${esc(tipJson)}" style="--led-color:${matchedSlices[0]?.color || getHostColor()};">
              <div class="host-led-tile-head">
                ${card.engineMenu ? engineButton(eng.label, slot) : `<span class="host-led-lp-wrap"><span class="host-led-lp">${esc(eng.label)}</span></span>`}
                <span class="host-led-pct">${pctText}</span>
              </div>
              ${barHtml}
            </div>
          `;
        })
        .join('');

      return `
        <section class="host-gpu-section ${sectionDimmed ? 'is-dimmed' : ''}" data-gpu-section="${card.gpuIdx}"
          ${card.engineMenu ? `data-engine-menu="${esc(JSON.stringify(card.engineMenu))}"` : ''}>
          ${renderHostGpuHeaderHtml(card, isMultiGpu)}
          <div class="host-gpu-bar-grid">${vramTileHtml}${tilesHtml}</div>
        </section>
      `;
    })
    .join('');

  return `
    <div class="host-rel-wrap is-legend-right ${hlCls}">
      <div class="host-gpu-stage">${sectionsHtml}</div>
      ${renderHostGpuLegendSidebar(gpuData, hoveredKey)}
    </div>
  `;
}
