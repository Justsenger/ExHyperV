import { bindSliderKeys } from './slider-keys.js';
import { isEnglish, t, tf } from '../i18n.js';
import { PROCESSOR_SECTIONS } from '../ui-design-data.js';
import { getVmFieldCondition } from '../vm-conditions.js';

export function renderProcessorTopology({ sec, appCtx, host, renderProcessorSection }) {
  sec.fields.forEach((f) => {
    if (f.savedValue === undefined) f.savedValue = f.value;
  });
  if (!appCtx.state.topologyUiMode) appCtx.state.topologyUiMode = 'intent';

  const topoVm = appCtx.getVm();
  const vcpu = Math.max(1, appCtx.getEffectiveVmCores(topoVm));

  // Pure Planner: Convert between High-level Intent & Low-level WMI fields
  const readIntentFromFields = () => {
    const smt = appCtx.getProcessorField('SmtMode')?.value || 'Inherit';
    const maxPerNuma = Math.max(1, parseInt(appCtx.getProcessorField('MaxProcessorsPerNumaNode')?.value || String(vcpu), 10) || vcpu);
    const maxNumaPerSocket = Math.max(1, parseInt(appCtx.getProcessorField('MaxNumaNodesPerSocket')?.value || '1', 10) || 1);
    const maxPerL3Raw = parseInt(appCtx.getProcessorField('MaxProcessorCountPerL3')?.value || '0', 10) || 0;
    const maxClusterRaw = parseInt(appCtx.getProcessorField('MaxClusterCountPerSocket')?.value || '0', 10) || 0;
    const l3Dist = appCtx.getProcessorField('L3DistributionPolicy')?.value || 'SmallToLarge';
    const l3Ways = parseInt(appCtx.getProcessorField('L3CacheWays')?.value || '0', 10) || 0;

    const numaCount = Math.max(1, Math.min(vcpu, Math.ceil(vcpu / maxPerNuma)));
    const socketCount = Math.max(1, Math.min(numaCount, Math.ceil(numaCount / maxNumaPerSocket)));
    const vpPerNode = Math.ceil(vcpu / numaCount);
    const l3PerNode = maxPerL3Raw > 0 ? Math.max(1, Math.ceil(vpPerNode / maxPerL3Raw)) : 0; // 0 = 自动

    return {
      smt,
      socketCount,
      numaCount,
      l3PerNode,
      clustersPerSocket: maxClusterRaw, // 0 = 自动, 1..8
      l3Dist,
      l3Ways,
      // Derived WMI values:
      wmiMaxPerNuma: maxPerNuma,
      wmiMaxNumaPerSocket: maxNumaPerSocket,
      wmiMaxPerL3: maxPerL3Raw,
      wmiMaxCluster: maxClusterRaw
    };
  };

  // Compute exact Hyper-V achievable discrete counts for NUMA & Sockets
  const getAchievableCounts = (total) => {
    const set = new Set();
    for (let k = 1; k <= total; k++) {
      set.add(Math.ceil(total / k));
    }
    return Array.from(set).sort((a, b) => a - b);
  };
  const validNumaSteps = getAchievableCounts(vcpu);
  const snapToSteps = (val, steps) =>
    steps.reduce((best, s) => (Math.abs(s - val) < Math.abs(best - val) ? s : best), steps[0]);

  const writeIntentToFields = (intent) => {
    const validNuma = snapToSteps(Math.max(1, Math.min(vcpu, intent.numaCount)), validNumaSteps);
    const validSocketSteps = getAchievableCounts(validNuma);
    const validSockets = snapToSteps(Math.max(1, Math.min(validNuma, intent.socketCount)), validSocketSteps);
    // Find exact MaxProcessorsPerNumaNode that yields validNuma (prefer largest/evenly balanced)
    let maxPerNuma = Math.ceil(vcpu / validNuma);
    while (maxPerNuma > 1 && Math.ceil(vcpu / maxPerNuma) !== validNuma) maxPerNuma--;
    let maxNumaPerSocket = Math.ceil(validNuma / validSockets);
    while (maxNumaPerSocket > 1 && Math.ceil(validNuma / maxNumaPerSocket) !== validSockets) maxNumaPerSocket--;
    const vpPerNode = maxPerNuma;
    const maxPerL3 = intent.l3PerNode > 0 ? Math.max(1, Math.ceil(vpPerNode / intent.l3PerNode)) : '';
    const maxCluster = intent.clustersPerSocket > 0 ? String(Math.min(8, Math.max(1, intent.clustersPerSocket))) : '';

    const setF = (id, val) => {
      const f = appCtx.getProcessorField(id);
      if (f) f.value = String(val);
    };
    setF('SmtMode', intent.smt);
    setF('MaxProcessorsPerNumaNode', maxPerNuma);
    setF('MaxNumaNodesPerSocket', maxNumaPerSocket);
    setF('MaxProcessorCountPerL3', maxPerL3);
    setF('MaxClusterCountPerSocket', maxCluster);
    setF('L3DistributionPolicy', intent.l3Dist);
    setF('L3CacheWays', intent.l3Ways);
  };

  const computeL3BucketsPreview = (vpInNode, maxPerL3, policy) => {
    if (!maxPerL3 || maxPerL3 <= 0) return [`${vpInNode}`];
    const count = Math.ceil(vpInNode / maxPerL3);
    if (count <= 1) return [`${vpInNode}`];
    if (policy === 'EvenSmallToLarge' || policy === 'EvenLargeToSmall') {
      const base = Math.floor(vpInNode / count);
      const rem = vpInNode % count;
      const arr = Array.from({ length: count }, (_, i) => (i < rem ? base + 1 : base));
      return policy === 'EvenSmallToLarge' ? arr.reverse() : arr;
    }
    const full = count - 1;
    const rem = vpInNode - full * maxPerL3;
    const arr = [...Array(full).fill(maxPerL3), rem];
    return policy === 'SmallToLarge' ? arr.slice().reverse() : arr;
  };

  const cur = readIntentFromFields();
  const dynamicMemOn = Boolean(appCtx.getMemoryField('DynamicMemoryEnabled')?.value);
  const maxTopoSockets = dynamicMemOn ? 1 : (cur.smt === 'MultiThread' ? Math.max(1, Math.ceil(vcpu / 2)) : vcpu);
  const maxTopoNuma = dynamicMemOn ? 1 : vcpu;
  const isSingleVcpu = vcpu <= 1;
  const topoSocketSteps = validNumaSteps.filter((n) => n <= maxTopoSockets);
  if (!topoSocketSteps.length) topoSocketSteps.push(1);
  const topoNumaSteps = validNumaSteps.filter((n) => n <= maxTopoNuma);
  if (!topoNumaSteps.length) topoNumaSteps.push(1);
  const dynMemReason = t('开启动态内存时，虚拟 NUMA 与插槽拓扑会被 Hyper-V 自动折叠为单路单节点');
  const singleVcpuReason = t('当前仅 1 个 vCPU，无需拆分');
  const curVmForTopo = appCtx.getVm();
  const topoRuntimeLocked = !appCtx.isVmPoweredOff(curVmForTopo);
  const topoRunReason = topoRuntimeLocked ? t('需要先关闭虚拟机') : '';
  const topoVmDetail = curVmForTopo?.id ? (appCtx.getVmDetail?.(curVmForTopo.id) ?? appCtx.serverAdapter?.state?.vmDetailsByVm?.[curVmForTopo.id] ?? null) : null;
  const evalTopoCond = (propId) => getVmFieldCondition(curVmForTopo, topoVmDetail, `Processor.${propId}`, () => ({
    canModify: !topoRuntimeLocked,
    reason: topoRunReason
  }));
  const smtCond = evalTopoCond('SmtMode');
  const socketCond = evalTopoCond('MaxNumaNodesPerSocket');
  const numaCond = evalTopoCond('MaxProcessorsPerNumaNode');
  const l3Cond = evalTopoCond('MaxProcessorCountPerL3');
  const clusterCond = evalTopoCond('MaxClusterCountPerSocket');
  const l3DistCond = evalTopoCond('L3DistributionPolicy');
  const l3WaysCond = evalTopoCond('L3CacheWays');
  const smtLocked = !smtCond.canModify;
  const smtLockReason = !smtCond.canModify ? (smtCond.reason || topoRunReason) : '';
  const smtLockTone = smtCond.isHardUnsupported ? 'hard' : 'action';
  const socketCondLocked = !socketCond.canModify;
  const socketCondReason = socketCondLocked ? (socketCond.reason || topoRunReason) : '';
  const numaCondLocked = !numaCond.canModify;
  const numaCondReason = numaCondLocked ? (numaCond.reason || topoRunReason) : '';
  const l3CondLocked = !l3Cond.canModify;
  const l3CondReason = l3CondLocked ? (l3Cond.reason || topoRunReason) : '';
  const clusterLocked = !clusterCond.canModify;
  const clusterLockReason = clusterLocked ? (clusterCond.reason || topoRunReason) : '';
  const clusterLockTone = clusterCond.isHardUnsupported ? 'hard' : 'action';
  const l3DistCondLocked = !l3DistCond.canModify;
  const l3DistCondReason = l3DistCondLocked ? (l3DistCond.reason || topoRunReason) : '';
  const waysLocked = !l3WaysCond.canModify;
  const waysLockReason = waysLocked ? (l3WaysCond.reason || topoRunReason) : '';
  const waysLockTone = l3WaysCond.isHardUnsupported ? 'hard' : 'action';
  if (dynamicMemOn) {
    cur.numaCount = 1;
    cur.socketCount = 1;
  } else if (cur.socketCount > maxTopoSockets) {
    cur.socketCount = maxTopoSockets;
  }
  const vpPerNode = Math.ceil(vcpu / cur.numaCount);
  const totalL3 = cur.l3PerNode > 0 ? cur.numaCount * cur.l3PerNode : cur.numaCount;
  const hasUnevenL3 = cur.wmiMaxPerL3 > 0 && vpPerNode % cur.wmiMaxPerL3 !== 0 && Math.ceil(vpPerNode / cur.wmiMaxPerL3) > 1;
  const bucketArr = computeL3BucketsPreview(vpPerNode, cur.wmiMaxPerL3, cur.l3Dist);
  const coreDesc =
    cur.smt === 'SingleThread'
      ? tf('{0} 核 {1} 线程', vcpu, vcpu)
      : cur.smt === 'MultiThread'
      ? tf('{0} 核 {1} 线程', Math.max(1, Math.ceil(vcpu / 2)), vcpu)
      : tf('{0} vCPU（自动超线程）', vcpu);

  const isSecDirty = () => sec.fields.some((f) => f.value !== f.savedValue);

  if (appCtx.state.topologyUiMode === 'intent') {
    const smtLabel = appCtx.renderSettingLabelHtml(t('超线程'), t('自动：跟随宿主机每核心线程数。\n关闭：每个虚拟核心 1 个线程。\n开启：每 2 个逻辑 CPU 组成 1 个双线程物理核心。'), smtLockReason, smtLockTone);
    const socketDisabled = socketCondLocked || dynamicMemOn || isSingleVcpu || topoSocketSteps.length <= 1;
    const numaDisabled = numaCondLocked || dynamicMemOn || isSingleVcpu || topoNumaSteps.length <= 1;
    const l3Disabled = l3CondLocked || isSingleVcpu || vpPerNode <= 1;
    const l3DistReason = l3DistCondLocked
      ? l3DistCondReason
      : cur.l3PerNode === 0
        ? t('每节点 L3 域为自动，无需配置')
        : cur.l3PerNode === 1
          ? t('每节点 L3 域仅为 1 组，无需配置')
          : '';
    const socketLabel = appCtx.renderSettingLabelHtml(t('插槽'), t('设置虚拟机呈现给操作系统的虚拟 CPU 插槽数量，每个插槽可包含一个或多个 NUMA 节点。'), socketCondReason || (dynamicMemOn ? dynMemReason : isSingleVcpu ? singleVcpuReason : ''), socketCondLocked && socketCond.isHardUnsupported ? 'hard' : 'action');
    const numaLabel = appCtx.renderSettingLabelHtml(t('NUMA 节点'), t('设置虚拟 NUMA 节点数量，合理匹配宿主机节点可降低跨节点内存访问延迟。'), numaCondReason || (dynamicMemOn ? dynMemReason : isSingleVcpu ? singleVcpuReason : ''), numaCondLocked && numaCond.isHardUnsupported ? 'hard' : 'action');
    const l3CountLabel = appCtx.renderSettingLabelHtml(t('每节点 L3 域'), t('设置每个 NUMA 节点内拆分的虚拟 L3 缓存域数量（自动表示整节点共享 1 块 L3）。'), l3CondReason || (isSingleVcpu ? singleVcpuReason : vpPerNode <= 1 ? t('每个 NUMA 节点仅 1 个 vCPU，无需拆分') : ''), l3CondLocked && l3Cond.isHardUnsupported ? 'hard' : 'action');
    const clusterLabel = appCtx.renderSettingLabelHtml(t('每插槽簇数'), t('设置每个虚拟 CPU 插槽内划分的处理器簇数量（1～8，自动由 Hyper-V 默认处理）。'), clusterLockReason, clusterLockTone);
    const l3DistLabel = appCtx.renderSettingLabelHtml(
      t('L3 余数分配'),
      tf('当节点内 {0} 个核心无法被 {1} 组 L3 整除时，决定各缓存域的核心排布（当前：{2}）。', vpPerNode, cur.l3PerNode || 1, bucketArr.join(' + ')),
      l3DistReason
    );
    const l3WaysLabel = appCtx.renderSettingLabelHtml(t('L3 缓存路数'), t('设置传入虚拟化引擎的 L3 缓存相联路数参数（0 为默认）。'), waysLockReason, waysLockTone);

    const smtPills = [
      ['Inherit', t('自动')],
      ['SingleThread', t('关闭')],
      ['MultiThread', t('开启')]
    ]
      .map(
        ([val, text]) =>
          `<button type="button" class="isa-pill-btn ${cur.smt === val ? 'active' : ''}${smtLocked ? ' is-disabled' : ''}" data-topo-smt="${val}" ${smtLocked ? `disabled aria-disabled="true" title="${appCtx.escapeHtmlText(smtLockReason)}"` : ''}>${text}</button>`
      )
      .join('');

    const distLocked = l3DistCondLocked || cur.l3PerNode <= 1;
    const distPills = [
      ['SmallToLarge', t('由小到大')],
      ['LargeToSmall', t('由大到小')],
      ['EvenSmallToLarge', t('均匀小到大')],
      ['EvenLargeToSmall', t('均匀大到小')]
    ]
      .map(
        ([val, text]) =>
          `<button type="button" class="isa-pill-btn ${cur.l3Dist === val ? 'active' : ''}${distLocked ? ' is-disabled' : ''}" data-topo-dist="${val}" ${distLocked ? `disabled aria-disabled="true" title="${appCtx.escapeHtmlText(l3DistReason)}"` : ''}>${text}</button>`
      )
      .join('');

    const renderCoreTilesHtml = (startCpu, count) => {
      if (count > 24) {
        return `<span class="topo-core-chip">${tf('{0} 个逻辑 CPU（CPU {1}–{2}）', count, startCpu, startCpu + count - 1)}</span>`;
      }
      if (cur.smt === 'MultiThread') {
        const chips = [];
        for (let i = 0; i < count; i += 2) {
          const t0 = startCpu + i;
          const t1 = i + 1 < count ? startCpu + i + 1 : null;
          if (t1 === null) {
            chips.push(`<span class="topo-core-chip">${tf('核心 {0}', Math.floor(t0 / 2))}</span>`);
          } else {
            chips.push(
              `<span class="topo-core-chip is-smt">${tf('核心 {0}', Math.floor(t0 / 2))}<span class="topo-thread-tag">${t0}</span><span class="topo-thread-tag">${t1}</span></span>`
            );
          }
        }
        return chips.join('');
      }
      if (cur.smt === 'SingleThread') {
        return Array.from({ length: count }, (_, i) => `<span class="topo-core-chip">${tf('核心 {0}', startCpu + i)}</span>`).join('');
      }
      return Array.from({ length: count }, (_, i) => `<span class="topo-core-chip">CPU ${startCpu + i}</span>`).join('');
    };

    const renderSocketsDiagramHtml = () => {
      const numaSizes = [];
      let remVcpu = vcpu;
      for (let n = 0; n < cur.numaCount; n++) {
        const remNuma = cur.numaCount - n;
        const take = Math.ceil(remVcpu / remNuma);
        if (take > 0) {
          numaSizes.push(take);
          remVcpu -= take;
        }
      }
      const actualNumaCount = numaSizes.length;
      let nextCpuId = 0;
      let numaOffset = 0;
      return Array.from({ length: cur.socketCount }, (_, sIdx) => {
        const remainingSockets = cur.socketCount - sIdx;
        const remainingNumas = actualNumaCount - numaOffset;
        if (remainingNumas <= 0) return '';
        const takeNumas = Math.min(cur.wmiMaxNumaPerSocket, Math.max(1, remainingNumas - (remainingSockets - 1)));
        const renderNodeContent = (nVcpus) => {
          const l3Buckets = cur.l3PerNode > 1 ? computeL3BucketsPreview(nVcpus, cur.wmiMaxPerL3, cur.l3Dist) : null;
          if (!l3Buckets) {
            const startId = nextCpuId;
            nextCpuId += nVcpus;
            return `<div class="topo-cores-wrap">${renderCoreTilesHtml(startId, nVcpus)}</div>`;
          }
          return `<div class="topo-l3-grid">${l3Buckets
            .map((bSize, lIdx) => {
              const startId = nextCpuId;
              nextCpuId += bSize;
              return `
                <div class="topo-l3-box">
                  <div class="topo-box-hdr">
                    <span>L3 ${lIdx}</span>
                    <span class="topo-box-sub">${tf('{0} 核', bSize)}</span>
                  </div>
                  <div class="topo-cores-wrap">${renderCoreTilesHtml(startId, bSize)}</div>
                </div>
              `;
            })
            .join('')}</div>`;
        };

        // Flatten: if this socket has only 1 NUMA, don't wrap in an extra NUMA box
        if (takeNumas === 1) {
          const nIdx = numaOffset++;
          const nVcpus = numaSizes[nIdx] || 1;
          const clusterBadge = cur.clustersPerSocket > 0 ? tf('，{0} 簇', cur.clustersPerSocket) : '';
          return `
            <div class="topo-socket-box">
              <div class="topo-box-hdr">
                <span>${tf('插槽 {0}', sIdx)}</span>
                <span class="topo-box-sub" style="color:var(--VmHeaderCheckedBrush);">NUMA ${nIdx}${clusterBadge}</span>
              </div>
              ${renderNodeContent(nVcpus)}
            </div>
          `;
        }

        const socketNumasHtml = Array.from({ length: takeNumas }, () => {
          const nIdx = numaOffset++;
          const nVcpus = numaSizes[nIdx] || 1;
          return `
            <div class="topo-numa-box">
              <div class="topo-box-hdr">
                <span style="color:var(--VmHeaderCheckedBrush);">NUMA ${nIdx}</span>
                <span class="topo-box-sub">${tf('{0} 核', nVcpus)}</span>
              </div>
              ${renderNodeContent(nVcpus)}
            </div>
          `;
        }).join('');

        const clusterBadge = cur.clustersPerSocket > 0 ? tf('，{0} 簇', cur.clustersPerSocket) : '';
        return `
          <div class="topo-socket-box">
            <div class="topo-box-hdr">
              <span>${tf('插槽 {0}', sIdx)}</span>
              <span class="topo-box-sub">${takeNumas} NUMA${clusterBadge}</span>
            </div>
            <div class="topo-numa-grid">${socketNumasHtml}</div>
          </div>
        `;
      }).join('');
    };

    const getStageClass = () =>
      `topo-diagram-stage ${cur.socketCount <= 1 ? 'is-single' : 'is-two'}`;

    const formatTopoHint = (kind, val) => {
      if (kind === 'socket') return isEnglish() ? `${val} socket(s)` : `${val} 路`;
      if (kind === 'numa') return tf('{0} 个', val);
      if (kind === 'l3') return val > 1 ? tf('{0} 组', val) : t('自动');
      if (kind === 'cluster') return val > 0 ? tf('{0} 簇', val) : t('自动');
      if (kind === 'ways') return val > 0 ? tf('{0} 路', val) : t('默认');
      return String(val);
    };

    const renderTopoSliderHtml = (kind, val, minVal, maxVal, hintText = '', forceDisabled = false) => {
      const span = Math.max(1, maxVal - minVal);
      const isDis = forceDisabled || maxVal <= minVal;
      const ratio = maxVal <= minVal ? 0 : Math.max(0, Math.min(1, (val - minVal) / span));
      return `
        <div
          class="winui-energy-slider mode-grip thumb-slim-bar ${isDis ? 'is-disabled' : ''}"
          data-topo-slider="${kind}"
          style="--energy-ratio:${ratio.toFixed(4)};"
          role="slider"
          aria-valuemin="${minVal}"
          aria-valuemax="${maxVal}"
          aria-valuenow="${val}"
          tabindex="${isDis ? '-1' : '0'}"
        >
          <div class="winui-energy-tooltip" data-topo-tooltip="${kind}">${appCtx.escapeHtmlText(hintText || formatTopoHint(kind, val))}</div>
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
      `;
    };

    const advParts = [];
    if (cur.l3PerNode > 1) advParts.push(tf('{0} 组 L3', cur.l3PerNode));
    if (cur.clustersPerSocket > 0) advParts.push(tf('{0} 簇', cur.clustersPerSocket));
    if (cur.l3Ways > 0) advParts.push(tf('{0} 路缓存', cur.l3Ways));
    const advSummary = advParts.length > 0 ? advParts.join(t('，')) : t('默认（无需调整）');

    host.innerHTML = `
      <div class="proc-group-stack" style="gap:8px;">
        <div class="isa-grid-2x2" style="gap:8px;">
          <div class="isa-card uniform-1row span-2 ${smtLocked ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${smtLabel}
              <div class="isa-pill-track cols-3" style="width:310px;flex-shrink:0;">
                ${smtPills}
              </div>
            </div>
          </div>

          <div class="compute-energy-card is-top-right topo-slider-card ${socketDisabled ? 'is-disabled' : ''}">
            <div class="energy-card-head">
              ${socketLabel}
              <div class="energy-val-inline">
                <span class="energy-num-input compact-num" id="topoSocketValText" style="border:none;background:transparent;padding:0;">${cur.socketCount}</span>
                <span class="energy-num-unit">${t('路')}</span>
              </div>
            </div>
            ${renderTopoSliderHtml('socket', Math.max(0, topoSocketSteps.indexOf(snapToSteps(cur.socketCount, topoSocketSteps))), 0, Math.max(0, topoSocketSteps.length - 1), formatTopoHint('socket', cur.socketCount), socketDisabled)}
          </div>

          <div class="compute-energy-card is-top-right topo-slider-card ${numaDisabled ? 'is-disabled' : ''}">
            <div class="energy-card-head">
              ${numaLabel}
              <div class="energy-val-inline">
                <span class="energy-num-input compact-num" id="topoNumaValText" style="border:none;background:transparent;padding:0;">${cur.numaCount}</span>
                <span class="energy-num-unit">${t('个')}</span>
              </div>
            </div>
            ${renderTopoSliderHtml('numa', Math.max(0, topoNumaSteps.indexOf(snapToSteps(cur.numaCount, topoNumaSteps))), 0, Math.max(0, topoNumaSteps.length - 1), formatTopoHint('numa', cur.numaCount), numaDisabled)}
          </div>

          <div class="compute-energy-card is-top-right topo-slider-card ${l3Disabled ? 'is-disabled' : ''}" id="topoL3Card">
            <div class="energy-card-head">
              ${l3CountLabel}
              <div class="energy-val-inline">
                <span class="energy-num-input compact-num" id="topoL3ValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.l3PerNode > 1 ? cur.l3PerNode : t('自动')}</span>
                <span class="energy-num-unit" id="topoL3UnitText">${cur.l3PerNode > 1 ? t('组') : ''}</span>
              </div>
            </div>
            ${renderTopoSliderHtml('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1, 1, Math.max(1, vpPerNode), formatTopoHint('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1), l3Disabled)}
          </div>

          <div class="compute-energy-card is-top-right topo-slider-card ${clusterLocked ? 'is-disabled' : ''}">
            <div class="energy-card-head">
              ${clusterLabel}
              <div class="energy-val-inline">
                <span class="energy-num-input compact-num" id="topoClusterValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.clustersPerSocket > 0 ? cur.clustersPerSocket : t('自动')}</span>
                <span class="energy-num-unit" id="topoClusterUnitText">${cur.clustersPerSocket > 0 ? t('簇') : ''}</span>
              </div>
            </div>
            ${renderTopoSliderHtml('cluster', cur.clustersPerSocket, 0, 8, formatTopoHint('cluster', cur.clustersPerSocket), clusterLocked)}
          </div>

          <div class="isa-card uniform-1row span-2 ${cur.l3PerNode <= 1 || l3DistCondLocked ? 'is-disabled' : ''}" id="topoL3DistCard">
            <div class="isa-card-row">
              ${l3DistLabel}
              <div class="isa-pill-track cols-4" style="width:388px;flex-shrink:0;">
                ${distPills}
              </div>
            </div>
          </div>

          <div class="compute-energy-card is-top-right span-2 topo-slider-card ${waysLocked ? 'is-disabled' : ''}">
            <div class="energy-card-head">
              ${l3WaysLabel}
              <div class="energy-val-inline">
                <span class="energy-num-input compact-num" id="topoWaysValText" style="border:none;background:transparent;padding:0;width:auto;">${cur.l3Ways > 0 ? cur.l3Ways : t('默认')}</span>
                <span class="energy-num-unit" id="topoWaysUnitText">${cur.l3Ways > 0 ? t('路') : ''}</span>
              </div>
            </div>
            ${renderTopoSliderHtml('ways', Math.min(64, cur.l3Ways), 0, 64, formatTopoHint('ways', cur.l3Ways), waysLocked)}
          </div>
        </div>

        <div class="topo-canvas-card" style="gap:8px;padding:10px 12px;">
          <div class="topo-box-hdr">
            <span>${t('预览')}</span>
            <span class="topo-box-sub">${tf('共 {0} 逻辑 CPU', vcpu)}</span>
          </div>
          <div class="${getStageClass()}" id="topoDiagramStage">
            ${renderSocketsDiagramHtml()}
          </div>
        </div>
      </div>
    `;
    appCtx.setPageTabsTrailingAction(
      `<button class="winui-btn" id="procGroupRevertBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('撤销')}</button><button class="winui-btn accent" id="procGroupApplyBtn" ${isSecDirty() ? '' : 'disabled'} type="button">${t('应用')}</button>`,
      null
    );

    host.querySelector('#topoAdvToggleBtn')?.addEventListener('click', () => {
      appCtx.state.topoAdvancedOpen = !appCtx.state.topoAdvancedOpen;
      renderProcessorSection(host, sec);
      appCtx.bindSettingsHostControls(host);
    });

    host.querySelectorAll('[data-topo-slider]').forEach((sliderEl) => {
      const kind = sliderEl.getAttribute('data-topo-slider');
      const minVal = Number(sliderEl.getAttribute('aria-valuemin') || '0');
      const maxVal = Number(sliderEl.getAttribute('aria-valuemax') || '1');
      if (maxVal <= minVal) return;

      const applyTopoVal = (nextVal) => {
        if (sliderEl.classList.contains('is-disabled')) return;
        const curVpPerNode = Math.ceil(vcpu / cur.numaCount);
        if (kind === 'socket') {
          const stepIdx = Math.max(0, Math.min(topoSocketSteps.length - 1, Math.round(nextVal)));
          cur.socketCount = topoSocketSteps[stepIdx] ?? 1;
          if (cur.numaCount < cur.socketCount) cur.numaCount = cur.socketCount;
          const validForSock = getAchievableCounts(cur.numaCount);
          if (!validForSock.includes(cur.socketCount)) {
            cur.numaCount = snapToSteps(cur.numaCount, topoNumaSteps.filter((n) => getAchievableCounts(n).includes(cur.socketCount)));
          }
        } else if (kind === 'numa') {
          const stepIdx = Math.max(0, Math.min(topoNumaSteps.length - 1, Math.round(nextVal)));
          cur.numaCount = topoNumaSteps[stepIdx] ?? 1;
          if (cur.socketCount > cur.numaCount) cur.socketCount = cur.numaCount;
        } else if (kind === 'l3') {
          const l3Steps = getAchievableCounts(curVpPerNode);
          const snappedL3 = snapToSteps(Math.max(1, Math.min(curVpPerNode, nextVal)), l3Steps);
          cur.l3PerNode = snappedL3 <= 1 ? 0 : snappedL3;
        } else if (kind === 'cluster') {
          cur.clustersPerSocket = Math.max(0, Math.min(8, nextVal));
        } else if (kind === 'ways') {
          cur.l3Ways = Math.max(0, Math.min(64, nextVal));
        }

        writeIntentToFields(cur);
        const updated = readIntentFromFields();
        cur.socketCount = Math.min(maxTopoSockets, updated.socketCount);
        cur.numaCount = Math.min(maxTopoNuma, updated.numaCount);
        cur.l3PerNode = updated.l3PerNode;
        cur.clustersPerSocket = updated.clustersPerSocket;
        cur.l3Ways = updated.l3Ways;
        cur.wmiMaxPerNuma = updated.wmiMaxPerNuma;
        cur.wmiMaxNumaPerSocket = updated.wmiMaxNumaPerSocket;
        cur.wmiMaxPerL3 = updated.wmiMaxPerL3;
        cur.wmiMaxCluster = updated.wmiMaxCluster;

        const updateSliderUi = (k, val, lo, hi, hintText) => {
          const el = host.querySelector(`[data-topo-slider="${k}"]`);
          if (!el) return;
          const span = Math.max(1, hi - lo);
          el.style.setProperty('--energy-ratio', hi <= lo ? '0.0000' : Math.max(0, Math.min(1, (val - lo) / span)).toFixed(4));
          el.setAttribute('aria-valuenow', String(val));
          el.setAttribute('aria-valuemax', String(hi));
          const tip = host.querySelector(`[data-topo-tooltip="${k}"]`);
          if (tip && hintText !== undefined) tip.textContent = hintText;
        };

        const nextVpPerNode = Math.ceil(vcpu / cur.numaCount);
        const sockIdx = Math.max(0, topoSocketSteps.indexOf(snapToSteps(cur.socketCount, topoSocketSteps)));
        const numaIdx = Math.max(0, topoNumaSteps.indexOf(snapToSteps(cur.numaCount, topoNumaSteps)));
        updateSliderUi('socket', sockIdx, 0, Math.max(0, topoSocketSteps.length - 1), formatTopoHint('socket', cur.socketCount));
        updateSliderUi('numa', numaIdx, 0, Math.max(0, topoNumaSteps.length - 1), formatTopoHint('numa', cur.numaCount));
        updateSliderUi('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1, 1, Math.max(1, nextVpPerNode), formatTopoHint('l3', cur.l3PerNode > 1 ? cur.l3PerNode : 1));
        updateSliderUi('cluster', cur.clustersPerSocket, 0, 8, formatTopoHint('cluster', cur.clustersPerSocket));
        updateSliderUi('ways', Math.min(64, cur.l3Ways), 0, 64, formatTopoHint('ways', cur.l3Ways));
        const l3Card = host.querySelector('#topoL3Card');
        if (l3Card) l3Card.classList.toggle('is-disabled', l3CondLocked || isSingleVcpu || nextVpPerNode <= 1);

        const setT = (id, val) => {
          const el = host.querySelector(`#${id}`);
          if (el) el.textContent = val;
        };
        setT('topoSocketValText', String(cur.socketCount));
        setT('topoNumaValText', String(cur.numaCount));
        setT('topoL3ValText', cur.l3PerNode > 1 ? String(cur.l3PerNode) : t('自动'));
        setT('topoL3UnitText', cur.l3PerNode > 1 ? t('组') : '');
        setT('topoClusterValText', cur.clustersPerSocket > 0 ? String(cur.clustersPerSocket) : t('自动'));
        setT('topoClusterUnitText', cur.clustersPerSocket > 0 ? t('簇') : '');
        setT('topoWaysValText', cur.l3Ways > 0 ? String(cur.l3Ways) : t('默认'));
        setT('topoWaysUnitText', cur.l3Ways > 0 ? t('路') : '');

        const distCard = host.querySelector('#topoL3DistCard');
        if (distCard) {
          const nextDistLocked = l3DistCondLocked || cur.l3PerNode <= 1;
          distCard.classList.toggle('is-disabled', nextDistLocked);
          distCard.querySelectorAll('[data-topo-dist]').forEach((b) => {
            b.disabled = nextDistLocked;
            b.classList.toggle('is-disabled', nextDistLocked);
            if (nextDistLocked) b.setAttribute('aria-disabled', 'true');
            else b.removeAttribute('aria-disabled');
          });
        }

        const parts = [];
        if (cur.l3PerNode > 1) parts.push(tf('{0} 组 L3', cur.l3PerNode));
        if (cur.clustersPerSocket > 0) parts.push(tf('{0} 簇', cur.clustersPerSocket));
        if (cur.l3Ways > 0) parts.push(tf('{0} 路缓存', cur.l3Ways));
        setT('topoAdvSummaryText', parts.length > 0 ? parts.join(t('，')) : t('默认（无需调整）'));

        const stage = host.querySelector('#topoDiagramStage');
        if (stage) {
          stage.className = getStageClass();
          stage.innerHTML = renderSocketsDiagramHtml();
        }
        const dirty = isSecDirty();
        const rev = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupRevertBtn'));
        const app = /** @type {HTMLButtonElement | null} */ (document.getElementById('procGroupApplyBtn'));
        if (rev) rev.disabled = !dirty;
        if (app) app.disabled = !dirty;
      };

      const updateFromClientX = (clientX) => {
        const rect = sliderEl.getBoundingClientRect();
        const ratio = Math.max(0, Math.min(1, (clientX - rect.left) / Math.max(1, rect.width)));
        const liveMax = Number(sliderEl.getAttribute('aria-valuemax') || maxVal);
        applyTopoVal(Math.round(minVal + ratio * (liveMax - minVal)));
      };

      bindSliderKeys(sliderEl, applyTopoVal);
      sliderEl.addEventListener('pointerdown', (e) => {
        if (e.button !== 0 || sliderEl.classList.contains('is-disabled')) return;
        e.preventDefault();
        sliderEl.focus({ preventScroll: true });
        sliderEl.classList.add('is-dragging');
        sliderEl.setPointerCapture(e.pointerId);
        updateFromClientX(e.clientX);
      });
      sliderEl.addEventListener('pointermove', (e) => {
        if (!sliderEl.classList.contains('is-dragging')) return;
        updateFromClientX(e.clientX);
      });
      const endDrag = (e) => {
        if (!sliderEl.classList.contains('is-dragging')) return;
        sliderEl.classList.remove('is-dragging');
        if (sliderEl.hasPointerCapture?.(e.pointerId)) {
          sliderEl.releasePointerCapture(e.pointerId);
        }
      };
      sliderEl.addEventListener('pointerup', endDrag);
      sliderEl.addEventListener('pointercancel', endDrag);
    });

    host.querySelectorAll('[data-topo-smt]').forEach((btn) => {
      btn.addEventListener('keydown', (e) => {
        if (smtLocked && (e.key === 'Enter' || e.key === ' ')) {
          e.preventDefault();
        }
      });
      btn.addEventListener('click', () => {
        if (smtLocked || btn.disabled || btn.getAttribute('aria-disabled') === 'true' || btn.classList.contains('is-disabled')) return;
        cur.smt = btn.getAttribute('data-topo-smt');
        writeIntentToFields(cur);
        renderProcessorSection(host, sec);
        appCtx.bindSettingsHostControls(host);
      });
    });

    host.querySelectorAll('[data-topo-dist]').forEach((btn) => {
      btn.addEventListener('keydown', (e) => {
        if ((l3DistCondLocked || cur.l3PerNode <= 1) && (e.key === 'Enter' || e.key === ' ')) {
          e.preventDefault();
        }
      });
      btn.addEventListener('click', () => {
        if (l3DistCondLocked || cur.l3PerNode <= 1 || btn.disabled || btn.getAttribute('aria-disabled') === 'true' || btn.classList.contains('is-disabled')) return;
        cur.l3Dist = btn.getAttribute('data-topo-dist');
        writeIntentToFields(cur);
        renderProcessorSection(host, sec);
        appCtx.bindSettingsHostControls(host);
      });
    });

    host.querySelectorAll('[data-topo-step]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (topoRuntimeLocked || btn.disabled) return;
        const kind = btn.getAttribute('data-topo-step');
        const dir = Number(btn.getAttribute('data-dir'));
        if (kind === 'socket') {
          cur.socketCount = Math.max(1, Math.min(vcpu, cur.socketCount + dir));
          if (cur.numaCount < cur.socketCount) cur.numaCount = cur.socketCount;
        } else if (kind === 'numa') {
          cur.numaCount = Math.max(1, Math.min(vcpu, cur.numaCount + dir));
          if (cur.socketCount > cur.numaCount) cur.socketCount = cur.numaCount;
        } else if (kind === 'l3') {
          const nextL3 = cur.l3PerNode === 0 && dir > 0 ? 2 : cur.l3PerNode === 2 && dir < 0 ? 0 : cur.l3PerNode + dir;
          cur.l3PerNode = Math.max(0, Math.min(vpPerNode, nextL3));
        } else if (kind === 'cluster') {
          cur.clustersPerSocket = Math.max(0, Math.min(8, cur.clustersPerSocket + dir));
        } else if (kind === 'ways') {
          cur.l3Ways = Math.max(0, Math.min(1024, cur.l3Ways + dir));
        }
        writeIntentToFields(cur);
        renderProcessorSection(host, sec);
        appCtx.bindSettingsHostControls(host);
      });
    });

    host.querySelector('#topoWaysInput')?.addEventListener('change', (e) => {
      if (topoRuntimeLocked) return;
      cur.l3Ways = Math.max(0, Math.min(1024, parseInt(e.target.value || '0', 10) || 0));
      writeIntentToFields(cur);
      renderProcessorSection(host, sec);
      appCtx.bindSettingsHostControls(host);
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
        const isStillOnTopo = () =>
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
          .catch((err) => appCtx.showNotice(err, 'error', { fallback: t('保存处理器配置失败') }))
          .finally(() => {
            delete savingMap[targetVmId];
            endWrite?.();
            if (isStillOnTopo()) {
              renderProcessorSection(host, sec);
              appCtx.bindSettingsHostControls(host);
            }
          });
        return;
      }
      sec.fields.forEach((f) => {
        f.savedValue = f.value;
      });
      renderProcessorSection(host, sec);
      appCtx.bindSettingsHostControls(host);
      appCtx.showNotice(t('已应用'));
    });
    return;
  }
}
