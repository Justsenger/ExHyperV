/* VM overview telemetry, charts, KV grids, resource canvases, and Task Manager rail. */
import { networkScale, networkTraceSvg } from '../network-chart.js';
import { t, tf, tk } from '../i18n.js';
import { MEMORY_SECTIONS, PROCESSOR_SECTIONS, renderNpuIconSvg } from '../ui-design-data.js';
import { openHostFsPicker } from '../host-fs-picker.js';

export function createVmOverview(appCtx) {
  function buildChartGridSvg(rows = 4, cols = 6) {
    const w = 240;
    const h = 100;
    const lines = [];
    for (let c = 1; c < cols; c++) {
      const x = ((w * c) / cols).toFixed(2);
      lines.push(`<line x1="${x}" y1="0" x2="${x}" y2="${h}" stroke="var(--VmChartGridBrush)" stroke-width="0.75" vector-effect="non-scaling-stroke" />`);
    }
    for (let r = 1; r < rows; r++) {
      const y = ((h * r) / rows).toFixed(2);
      lines.push(`<line x1="0" y1="${y}" x2="${w}" y2="${y}" stroke="var(--VmChartGridBrush)" stroke-width="0.75" vector-effect="non-scaling-stroke" />`);
    }
    return `<svg class="vm-usage-chart-grid-svg" viewBox="0 0 ${w} ${h}" preserveAspectRatio="none" aria-hidden="true">${lines.join('')}</svg>`;
  }

  // Generate smooth SVG area + stroke path for VmUsageChart when VM is running
  function buildChartSvg(points, isGpu = false, opts = {}) {
    const w = 240;
    const h = 100;
    const step = w / Math.max(1, points.length - 1);
    const coords = points.map((v, idx) => {
      const x = (idx * step).toFixed(1);
      const y = (h - Math.max(1, Math.min(98, Number(v) || 0))).toFixed(1);
      return `${x},${y}`;
    });
    const linePts = coords.join(' ');
    const areaPts = `0,${h} ${linePts} ${w},${h}`;
    const strokeColor = opts.strokeColor || 'var(--VmAccentBrush)';
    const fillColor = opts.fillColor || (isGpu ? 'var(--VmGpuChartFillBrush)' : 'var(--VmChartFillBrush)');
    const strokeWidth = opts.strokeWidth ?? (opts.isMemory ? 1.4 : 1.15);
    return `
      <svg class="vm-usage-chart-svg" viewBox="0 0 ${w} ${h}" preserveAspectRatio="none">
        <polygon points="${areaPts}" fill="${fillColor}" />
        <polyline points="${linePts}" fill="none" stroke="${strokeColor}" stroke-width="${strokeWidth}" stroke-linejoin="round" vector-effect="non-scaling-stroke" />
      </svg>
    `;
  }

  function createUsageChartHtml(caption, active, valueText, points = [], isGpu = false, customHeight = null, scale = null, opts = {}) {
    const hNum = Number(customHeight) || 84;
    const gridRows = hNum >= 120 ? 5 : 4;
    const gridCols = opts.gridCols ?? (hNum >= 120 ? 8 : isGpu ? 6 : 4);
    const styleParts = [];
    if (customHeight) styleParts.push(`height:${customHeight}px`);
    if (opts.borderColor) styleParts.push(`border-color:${opts.borderColor}`);
    const styleAttr = styleParts.length ? `style="${styleParts.join(';')};"` : '';
    const strokeColor = opts.strokeColor || 'var(--VmAccentBrush)';
    const extraCls = opts.disabled ? ' is-engine-unbound' : '';
    return `
      <div class="vm-usage-chart${extraCls}" ${styleAttr}>
        ${buildChartGridSvg(gridRows, gridCols)}
        <span class="vm-usage-chart-caption">${caption}</span>
        ${active && scale ? networkTraceSvg(points, scale, strokeColor) : active && points.length > 1 ? buildChartSvg(points, isGpu, opts) : ''}
        ${active && valueText ? `<span class="vm-usage-chart-value">${appCtx.escapeHtmlText(valueText)}</span>` : ''}
      </div>
    `;
  }

  function renderSparkThumbSvg(points, active, strokeColor = 'var(--VmAccentBrush)', fillColor = 'var(--VmChartFillBrush)') {
    const w = 52;
    const h = 46;
    if (!active || points.length < 2) {
      return '';
    }
    const step = w / (points.length - 1);
    const coords = points.map((v, idx) => {
      const x = (idx * step).toFixed(1);
      const y = (h - Math.max(3, Math.min(h - 4, (v / 100) * (h - 6) + 3))).toFixed(1);
      return `${x},${y}`;
    });
    const linePts = coords.join(' ');
    const areaPts = `0,${h} ${linePts} ${w},${h}`;
    return `
      <svg viewBox="0 0 ${w} ${h}" preserveAspectRatio="none">
        <polygon points="${areaPts}" fill="var(--spark-fill, ${fillColor})" />
        <polyline points="${linePts}" fill="none" stroke="var(--spark-stroke, ${strokeColor})" stroke-width="1.1" stroke-linejoin="round" vector-effect="non-scaling-stroke" />
      </svg>
    `;
  }

  function getCoreSample(idx) {
    const vm = appCtx.getVm();
    if (appCtx.serverAdapter.isLive) {
      const perCore = vm?.telemetry?.perCoreHistories?.[idx];
      if (!Array.isArray(perCore) || perCore.length === 0) {
        return { base: null, pts: [] };
      }
      const latest = Number(perCore[perCore.length - 1]);
      return { base: Number.isFinite(latest) ? latest : null, pts: perCore.slice(-60) };
    }
    const base = 14 + ((idx * 11) % 36);
    const pts = [base - 6, base + 4, base - 2, base + 9, base + 3, base + 12, base];
    return { base, pts };
  }

  const STRESS_GPUS = [
    {
      id: 'stress-gpu-0',
      name: tk('NVIDIA GeForce RTX 4090 Laptop GPU (DDA 直通)'),
      vendor: 'NVIDIA',
      memoryText: '24564 MB',
      driverVersion: '32.0.15.6636',
      instanceId: 'PCI\\VEN_10DE&DEV_2684&SUBSYS_409010DE&REV_A1\\4&2C8B14A&0&0008'
    },
    {
      id: 'stress-gpu-1',
      name: tk('AMD Radeon(TM) RX 7900 XTX Workstation Edition (GPU-P 分区 50%)'),
      vendor: 'AMD',
      memoryText: '24576 MB',
      driverVersion: '31.0.24002.92',
      instanceId: 'PCI\\VEN_1002&DEV_744C&SUBSYS_0E3A1002&REV_C8\\6&18C2F1A&0&00000009'
    }
  ];

  const STRESS_DISKS = [
    {
      key: 's-disk-0',
      title: 'Windows11_24H2_Enterprise_SystemBoot_OSDisk_Gen2.vhdx',
      subtitle: tk('动态扩展 (SCSI 0:0)'),
      glyph: '\uEC59',
      fileSizeText: '68.4 GB',
      capacityText: '128 GB',
      ratio: 0.534,
      readRate: '2.4 MB/s',
      writeRate: '610 KB/s',
      path: 'D:\\Hyper-V\\VMs\\Prod-Cluster\\Windows11_24H2_Enterprise_SystemBoot_OSDisk_Gen2.vhdx'
    },
    {
      key: 's-disk-1',
      title: 'Production_SQL_Server_Cluster_Node01_TransactionLogs_Volume.vhdx',
      subtitle: tk('固定大小 (SCSI 0:1)'),
      glyph: '\uEC59',
      fileSizeText: '184.2 GB',
      capacityText: '512 GB',
      ratio: 0.36,
      readRate: '18.6 MB/s',
      writeRate: '9.4 MB/s',
      path: 'E:\\NVMe_Array_01\\SQL\\Production_SQL_Server_Cluster_Node01_TransactionLogs_Volume.vhdx'
    },
    {
      key: 's-disk-2',
      title: 'NVMe_Scratch_Cache_TempDB_HighIOPS_Passthrough_Disk_03.vhdx',
      subtitle: tk('物理直通 (SCSI 0:2)'),
      glyph: '\uEC59',
      fileSizeText: '12.8 GB',
      capacityText: '256 GB',
      ratio: 0.05,
      readRate: '420 KB/s',
      writeRate: '128 KB/s',
      path: '\\\\.\\PhysicalDrive4 (Samsung PM9A3 1.92TB U.3 Enterprise)'
    },
    {
      key: 's-disk-3',
      title: 'Cold_Archive_Backup_Snapshots_Repository_2026_Q4_Mirror.vhdx',
      subtitle: tk('差异磁盘 (SCSI 0:3)'),
      glyph: '\uEC59',
      fileSizeText: '410.0 GB',
      capacityText: '1 TB',
      ratio: 0.40,
      readRate: '0 KB/s',
      writeRate: '32 KB/s',
      path: 'Z:\\NAS_Mount\\Archives\\Cold_Archive_Backup_Snapshots_Repository_2026_Q4_Mirror.vhdx'
    }
  ];

  const STRESS_ADAPTERS = [
    {
      key: 's-net-0',
      title: tk('Microsoft Hyper-V 网络适配器 #1 — Intel(R) Ethernet Controller (3) I226-V'),
      subtitle: tk('外部高速虚拟交换机 (Default Uplink)'),
      mac: '00155D012A0B',
      ipv4: '172.24.118.94',
      ipv6: 'fe80::215:5dff:fe01:2a0b',
      txRate: '128 KB/s',
      rxRate: '4.6 MB/s'
    },
    {
      key: 's-net-1',
      title: tk('Microsoft Hyper-V 网络适配器 #2 — Mellanox ConnectX-6 Lx 25GbE SFP28 存储专网'),
      subtitle: tk('iSCSI / SMB Direct VLAN-104 专用交换机'),
      mac: '00155D012A0C',
      ipv4: '10.104.12.88',
      ipv6: 'fe80::215:5dff:fe01:2a0c',
      txRate: '14.2 MB/s',
      rxRate: '22.8 MB/s'
    },
    {
      key: 's-net-2',
      title: tk('Microsoft Hyper-V 网络适配器 #3 — Tailscale WireGuard Overlay Tunnel Adapter'),
      subtitle: tk('内网加密隔离交换机 (Internal Switch)'),
      mac: '00155D012A0D',
      ipv4: '100.89.14.2',
      ipv6: 'fd7a:115c:a1e0::2',
      txRate: '12 KB/s',
      rxRate: '64 KB/s'
    }
  ];

  function getEffectiveOverviewTarget() {
    const baseVm = appCtx.getVm();
    const baseGpus = appCtx.state.gpuAssignmentsByVm[baseVm.id] || [];
    if (!appCtx.state.stressDataMode) {
      return { vm: baseVm, gpuAssigns: baseGpus };
    }
    return {
      vm: {
        ...baseVm,
        cores: Math.max(12, baseVm.cores),
        memoryGb: 32.0,
        usedMemoryGb: 21.4,
        disks: STRESS_DISKS,
        adapters: STRESS_ADAPTERS
      },
      gpuAssigns: STRESS_GPUS
    };
  }

  // 4. Render Overview (状态) — Original + 3 Desktop-Native Interaction Modes
  function getOverviewTelemetry(vm, gpuAssigns) {
    appCtx.state.selectedGpuIdx = Math.min(appCtx.state.selectedGpuIdx, Math.max(0, gpuAssigns.length - 1));
    appCtx.state.selectedDiskIdx = Math.min(appCtx.state.selectedDiskIdx, Math.max(0, vm.disks.length - 1));
    appCtx.state.selectedNetIdx = Math.min(appCtx.state.selectedNetIdx, Math.max(0, vm.adapters.length - 1));
    const activeGpu = gpuAssigns[appCtx.state.selectedGpuIdx] || gpuAssigns[0] || null;
    const activeDisk = vm.disks[appCtx.state.selectedDiskIdx] || vm.disks[0];
    const activeNet = vm.adapters[appCtx.state.selectedNetIdx] || vm.adapters[0];
    const isLive = appCtx.serverAdapter.isLive;
    const hasCpuSample = !isLive || Number.isFinite(Number(vm.telemetry?.cpuPct));
    const cpuPctNum = isLive ? Number(vm.telemetry?.cpuPct ?? 0) : 24.8;
    const cpuPctText = vm.running ? (hasCpuSample ? `${cpuPctNum.toFixed(1)}%` : '--') : '0%';
    const cpuHist = isLive
      ? Array.isArray(vm.telemetry?.cpuHistory) && vm.telemetry.cpuHistory.length >= 2
        ? vm.telemetry.cpuHistory.slice(-60)
        : []
      : [18, 22, 20, 29, 26, 25, 25];
    const hasMemAvail = !isLive || vm.telemetry?.availablePercent != null || Number.isFinite(vm.usedMemoryGb);
    const memPctRaw = vm.running && vm.memoryGb > 0
      ? (isLive && vm.telemetry?.availablePercent != null
          ? Math.round(100 - Number(vm.telemetry.availablePercent))
          : Math.round((vm.usedMemoryGb / vm.memoryGb) * 100))
      : 0;
    const memPct = Math.min(100, Math.max(0, memPctRaw));
    const memHist = isLive
      ? Array.isArray(vm.telemetry?.memHistory) && vm.telemetry.memHistory.length >= 2
        ? vm.telemetry.memHistory.slice(-60)
        : []
      : [58, 60, 62, 65, 67, 69, memPct];
    const usedMemText = vm.running ? vm.usedMemoryGb.toFixed(1) : '0.0';
    const totalMemText = vm.memoryGb.toFixed(1);
    const availGb = vm.running ? Math.max(0, vm.memoryGb - vm.usedMemoryGb).toFixed(1) : vm.memoryGb.toFixed(1);
    const coreSamples = Array.from({ length: vm.cores }, (_, i) => getCoreSample(i));
    return {
      activeGpu,
      activeDisk,
      activeNet,
      cpuPctNum,
      cpuPctText,
      cpuHist,
      memPct,
      memHist,
      usedMemText,
      totalMemText,
      availGb,
      coreSamples
    };
  }

  function renderKvGridHtml(items, gridClass = '') {
    const cls = gridClass ? `dt-kv-grid ${gridClass}` : 'dt-kv-grid';
    return `
      <div class="${cls}">
        ${items
          .map(
            (it) => {
              const safeLabel = appCtx.escapeHtmlText(it.label);
              const safeValue = appCtx.escapeHtmlText(it.value);
              const safeCopy = it.copyVal ? appCtx.escapeHtmlText(it.copyVal) : '';
              const safeTitle = appCtx.escapeHtmlText(it.title || it.value);
              return `
          <div class="dt-kv-item">
            <span class="dt-kv-label">${safeLabel}</span>
            ${
              safeCopy
                ? `<button class="dt-copy-link" data-copy="${safeCopy}" title="${tf('点击复制：{0}', safeCopy)}"><span>${safeValue}</span><span class="fi" style="font-size:11px;opacity:0.55;">&#xE8C8;</span></button>`
                : `<span class="dt-kv-val ${it.mono ? 'mono' : ''}" title="${safeTitle}">${safeValue}</span>`
            }
          </div>
        `;
            }
          )
          .join('')}
      </div>
    `;
  }

  const CPU_TOPOLOGY_PRESETS = {
    single: 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz',
    mixed: 'AMD EPYC 9654 96-Core Processor × 1\nIntel(R) Xeon(R) Gold 6430 × 1'
  };

  function formatCpuTitleHtml(rawModel = '') {
    const lines = String(rawModel)
      .split(/\r?\n/)
      .map((line) => line.trim())
      .filter(Boolean);
    if (!lines.length) return 'CPU';
    return lines.map((line) => appCtx.escapeHtmlText(line)).join('<br>');
  }

  function getProcessorField(fieldId) {
    for (const sec of PROCESSOR_SECTIONS) {
      const hit = sec.fields?.find((f) => f.id === fieldId);
      if (hit) return hit;
    }
    return null;
  }

  const OVERVIEW_CATEGORY_PALETTE = {
    cpu: { stroke: '#3898EC', fill: 'rgba(56, 152, 236, 0.18)' },
    mem: { stroke: '#9D5CE6', fill: 'rgba(157, 92, 230, 0.15)' },
    gpu: { stroke: '#8B5CF6', fill: 'rgba(139, 92, 246, 0.18)' },
    disk: { stroke: '#4BA63A', fill: 'rgba(75, 166, 58, 0.18)' },
    net: { stroke: '#D946EF', fill: 'rgba(217, 70, 239, 0.18)' }
  };

  function resolveOverviewChartColors(kind, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    if (accentMode) {
      return {
        strokeColor: 'var(--VmAccentBrush)',
        fillColor: kind === 'gpu' ? 'var(--VmGpuChartFillBrush)' : 'var(--VmChartFillBrush)',
        borderColor: ''
      };
    }
    const pal = OVERVIEW_CATEGORY_PALETTE[kind] || OVERVIEW_CATEGORY_PALETTE.cpu;
    return {
      strokeColor: pal.stroke,
      fillColor: pal.fill,
      borderColor: `color-mix(in srgb, var(--ChartBorderBrush) 80%, ${pal.stroke} 20%)`
    };
  }

  function formatMemoryPairText(usedMib, totalMib, running, slashSpaced = true) {
    const total = Number(totalMib);
    if (!Number.isFinite(total) || total <= 0) return '--';
    const sep = slashSpaced ? ' / ' : '/';
    if (running && (usedMib === null || usedMib === undefined || !Number.isFinite(Number(usedMib)))) {
      return formatMibCapacitySmart(total).text;
    }
    const used = running ? Math.max(0, Number(usedMib) || 0) : 0;
    if (total >= 1048576) {
      const totalTb = total / 1048576;
      const usedTb = used / 1048576;
      if (used > 0 && Number(usedTb.toFixed(1)) === 0) {
        return `${formatMibCapacitySmart(used).text}${sep}${totalTb.toFixed(1)} TB`;
      }
      return `${usedTb.toFixed(1)}${sep}${totalTb.toFixed(1)} TB`;
    }
    if (total >= 1024) {
      const totalGb = total / 1024;
      const usedGb = used / 1024;
      if (used > 0 && Number(usedGb.toFixed(1)) === 0) {
        return `${Math.max(1, Math.round(used))} MB${sep}${totalGb.toFixed(1)} GB`;
      }
      return `${usedGb.toFixed(1)}${sep}${totalGb.toFixed(1)} GB`;
    }
    return `${Math.round(used)}${sep}${Math.round(total)} MB`;
  }

  function getCpuSummaryMeta(vm) {
    const affinitySec = PROCESSOR_SECTIONS.find((s) => s.kind === 'affinity');
    const hostCpuModel = appCtx.serverAdapter.isLive
      ? appCtx.state.hostCpuModel || 'CPU'
      : appCtx.state.hostCpuModel || affinitySec?.cpuModel || 'Snapdragon(R) X 12-core X1E80100 @ 3.40 GHz';
    const hasLiveDetail = !appCtx.serverAdapter.isLive || Boolean(vm?.id && appCtx.serverAdapter.state.vmDetailsByVm?.[vm.id]?.procRaw);
    if (!hasLiveDetail) {
      return { hostCpuModel, nestedText: '--', htText: '--', htTitle: '' };
    }
    const isaSaved = vm?.id ? appCtx.state.isaByVm?.[vm.id]?.saved : null;
    const nestedOn =
      isaSaved !== null && isaSaved !== undefined
        ? Boolean(isaSaved.nested)
        : Boolean(getProcessorField('ExposeVirtualizationExtensions')?.value);
    const smtVal = getProcessorField('SmtMode')?.value || 'Inherit';
    const htText = smtVal === 'MultiThread' ? t('开启') : smtVal === 'SingleThread' ? t('关闭') : t('自动');
    const htTitle =
      smtVal === 'MultiThread'
        ? t('同时多线程 (SMT)：多线程')
        : smtVal === 'SingleThread'
          ? t('同时多线程 (SMT)：单线程')
          : t('同时多线程 (SMT)：继承宿主机（自动）');
    return {
      hostCpuModel,
      nestedText: nestedOn ? t('开启') : t('关闭'),
      htText,
      htTitle
    };
  }

  function buildCpuCanvasHtml(vm, telemetry, chartHeight = 84, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    const meta = getCpuSummaryMeta(vm);
    const cOpts = resolveOverviewChartColors('cpu', accentMode);
    const coreCards = telemetry.coreSamples
      .map((s, i) => {
        const valText = s.base === null || s.base === undefined ? '--' : `${Number(s.base).toFixed(1)}%`;
        return createUsageChartHtml(`${i}`, vm.running, valText, s.pts, false, chartHeight, null, { ...cOpts, gridCols: 4 });
      })
      .join('');
    return `
      <div class="dt-core-grid">${coreCards}</div>
      <div class="dt-kv-grid is-title-first">
        <div class="dt-kv-item">
          <span class="dt-kv-title">${t('嵌套虚拟化')}</span>
          <span class="dt-kv-state">${meta.nestedText}</span>
        </div>
        <div class="dt-kv-item" title="${meta.htTitle}">
          <span class="dt-kv-title">${t('超线程')}</span>
          <span class="dt-kv-state">${meta.htText}</span>
        </div>
      </div>
    `;
  }

  function getMemoryField(fieldId) {
    for (const sec of MEMORY_SECTIONS) {
      const hit = sec.fields?.find((f) => f.id === fieldId);
      if (hit) return hit;
    }
    return null;
  }

  function formatMibCapacity(mib) {
    const n = Number(mib) || 0;
    if (n >= 1024) {
      const gb = n / 1024;
      return `${Number.isInteger(gb) ? gb : gb.toFixed(1)} GB`;
    }
    return `${Math.round(n)} MB`;
  }

  function formatMibCapacitySmart(mib) {
    const n = Number(mib) || 0;
    if (n >= 1048576) {
      const tb = n / 1048576;
      const num = Number.isInteger(tb) ? String(tb) : tb.toFixed(2).replace(/\.?0+$/, '');
      return { text: `${num} TB`, num, unit: 'TB' };
    }
    if (n >= 1024) {
      const gb = n / 1024;
      const num = Number.isInteger(gb) ? String(gb) : gb.toFixed(1).replace(/\.0$/, '');
      return { text: `${num} GB`, num, unit: 'GB' };
    }
    const num = String(Math.round(n));
    return { text: `${num} MB`, num, unit: 'MB' };
  }

  function ensureDemoMemoryRangeActive(vm) {
    if (!vm || vm._empty || appCtx.serverAdapter.isLive) return;
    const map = appCtx.ensureMemoryStateForVm(vm);
    if (map) {
      map.DynamicMemoryEnabled = { value: true, savedValue: true };
      map.Minimum = { value: '2048', savedValue: '2048' };
      map.Maximum = { value: '1048576', savedValue: '1048576' };
      if (!map.Startup || Number(map.Startup.savedValue ?? map.Startup.value) < 2048) {
        map.Startup = { value: '2048', savedValue: '2048' };
      }
    }
    vm.running = true;
    vm.stateText = tk('运行中');
    vm.uptime = vm.liveUptime || '00:18:42';
    const totalGb = Number(vm.memoryGb) > 0 ? Number(vm.memoryGb) : 2.0;
    const demoUsedGb = vm.usedMemoryGb > 0 && vm.usedMemoryGb <= totalGb ? vm.usedMemoryGb : Number((totalGb * 0.7).toFixed(2));
    vm.demandMemoryGb = demoUsedGb;
    vm.usedMemoryGb = demoUsedGb;
  }

  function getMemorySummaryMeta(vm, telemetry) {
    const hasLiveDetail = !appCtx.serverAdapter.isLive || Boolean(vm?.id && appCtx.serverAdapter.state.vmDetailsByVm?.[vm.id]?.memRaw);
    const vmMemMap = vm?.id ? appCtx.state.memoryByVm?.[vm.id] : null;
    const dynamicEnabled = hasLiveDetail
      ? Boolean(vmMemMap?.DynamicMemoryEnabled?.savedValue ?? vmMemMap?.DynamicMemoryEnabled?.value ?? getMemoryField('DynamicMemoryEnabled')?.value)
      : false;
    const minMib = Number(vmMemMap?.Minimum?.savedValue ?? vmMemMap?.Minimum?.value ?? getMemoryField('Minimum')?.value ?? 512);
    const maxMib = Number(vmMemMap?.Maximum?.savedValue ?? vmMemMap?.Maximum?.value ?? getMemoryField('Maximum')?.value ?? 16384);
    const assignedMib = Number(vmMemMap?.Startup?.savedValue ?? vmMemMap?.Startup?.value ?? Math.round((Number(vm?.memoryGb) || 0) * 1024));
    const hasDemand = vm.running && (!appCtx.serverAdapter.isLive || Number.isFinite(vm.demandMemoryGb));
    const demandMib = hasDemand
      ? Math.max(0, Math.round((appCtx.serverAdapter.isLive ? vm.demandMemoryGb : (vm.demandMemoryGb ?? vm.usedMemoryGb ?? 1.4)) * 1024))
      : null;
    const hasPressure = vm.running && (appCtx.serverAdapter.isLive ? Number.isFinite(vm.pressurePct) : true);
    const pressureValue = hasPressure
      ? (appCtx.serverAdapter.isLive ? Math.round(vm.pressurePct) : telemetry.memPct)
      : null;
    const smartPagingActive = appCtx.serverAdapter.isLive
      ? Boolean(vm.running && vm.smartPagingMiB > 0)
      : Boolean(vm.running && dynamicEnabled && appCtx.state.memSmartPagingAlert);
    const minSmart = formatMibCapacitySmart(minMib);
    const maxSmart = formatMibCapacitySmart(maxMib);
    const rangeText = `${minSmart.text} ~ ${maxSmart.text}`;

    return {
      hasLiveDetail,
      dynamicEnabled,
      minMib,
      maxMib,
      assignedMib,
      demandMib,
      rangeText,
      rangeHtml: appCtx.escapeHtmlText(rangeText),
      pressureText: hasPressure ? `${pressureValue}%` : '--',
      pressureHigh: Boolean(hasPressure && pressureValue > 100),
      demandText: demandMib !== null && demandMib >= 0 ? formatMibCapacitySmart(demandMib).text : '--',
      smartPagingActive,
      smartPagingText: smartPagingActive
        ? appCtx.serverAdapter.isLive
          ? tf('{0}（使用中）', formatMibCapacitySmart(vm.smartPagingMiB).text)
          : t('256 MB（使用中）')
        : ''
    };
  }

  function buildMemCanvasHtml(vm, telemetry, chartHeight = 184, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    const meta = getMemorySummaryMeta(vm, telemetry);
    const cOpts = resolveOverviewChartColors('mem', accentMode);
    const memSeries = telemetry.memHist || [];
    const chart = createUsageChartHtml(
      t('内存使用趋势'),
      vm.running,
      `${telemetry.memPct}%`,
      memSeries,
      false,
      chartHeight,
      null,
      { ...cOpts, isMemory: true, strokeWidth: 1.4, gridCols: 8 }
    );
    const itemDefs = [
      {
        title: t('动态内存'),
        valueHtml: appCtx.escapeHtmlText(!meta.hasLiveDetail ? '--' : meta.dynamicEnabled ? t('开启') : t('关闭')),
        tooltip: t('动态内存开关 (DynamicMemoryEnabled)'),
        wide: !meta.dynamicEnabled
      }
    ];
    if (meta.dynamicEnabled) {
      itemDefs.push({
        title: t('内存范围'),
        valueHtml: meta.rangeHtml,
        tooltip: t('动态内存上下限 (Minimum ~ Maximum)')
      });
    }
    itemDefs.push(
      {
        title: t('内存压力'),
        valueHtml: appCtx.escapeHtmlText(meta.pressureText),
        tooltip: t('虚拟机当前内存需求占已分配可见内存的百分比，超过 100% 表示内存吃紧'),
        caution: meta.pressureHigh
      },
      {
        title: t('内存需求'),
        valueHtml: appCtx.escapeHtmlText(meta.demandText),
        tooltip: t('当前估算的内存需求')
      }
    );
    if (meta.smartPagingActive) {
      itemDefs.push({
        title: t('智能分页'),
        valueHtml: appCtx.escapeHtmlText(meta.smartPagingText),
        tooltip: t('正在使用磁盘智能分页文件'),
        caution: true,
        wide: true
      });
    }
    const kvItems = itemDefs.map(
      (item) => `
        <div class="dt-kv-item${item.wide ? ' is-wide' : ''}" title="${appCtx.escapeHtmlText(item.tooltip)}">
          <span class="dt-kv-title">${item.title}</span>
          <span class="dt-kv-state${item.caution ? ' is-caution' : ''}">${item.valueHtml}</span>
        </div>
      `
    );
    return `
      ${chart}
      <div class="dt-kv-grid is-title-first">${kvItems.join('')}</div>
    `;
  }

  function isNpuDevice(gpu) {
    return String(gpu?.deviceKind || '').toLowerCase() === 'npu';
  }

  function parseMemoryTextGb(raw) {
    const cleaned = String(raw || '').replace(/,/g, '').trim();
    const match = cleaned.match(/^([\d.]+)\s*(TB|GB|MB)$/i);
    if (!match) return 0;
    const val = parseFloat(match[1]) || 0;
    const unit = match[2].toUpperCase();
    if (unit === 'TB') return val * 1024;
    if (unit === 'MB') return val / 1024;
    return val;
  }

  function normalizeGpuVendorText(raw) {
    const clean = String(raw || '').trim();
    if (!clean) return '--';
    const lower = clean.toLowerCase();
    if (lower === 'default' || lower === 'unknown' || lower === 'n/a' || lower === '--') return '--';
    return clean;
  }

  function normalizeGpuTitleText(gpu) {
    const isNpu = isNpuDevice(gpu);
    const raw = String(gpu?.name || gpu?.title || '').trim();
    if (!raw || raw.toLowerCase() === 'unknown device') return isNpu ? 'NPU' : 'GPU';
    return raw;
  }

  function formatMergedGpuMemory(gpu, active) {
    const isNpu = isNpuDevice(gpu);
    const rawDedicated = String(gpu?.memoryText || '').replace(/,/g, '').trim();
    const rawShared = String(gpu?.sharedMemoryText || '').replace(/,/g, '').trim();
    const dedicatedBytes = Number(gpu?.memoryBytes ?? gpu?.dedicatedMemoryBytes);
    const isUma = Number.isFinite(dedicatedBytes)
      ? dedicatedBytes <= 512 * 1024 * 1024
      : (parseMemoryTextGb(rawDedicated) <= 0.5);
    const totalText = isNpu
      ? (rawShared && rawShared !== '--' ? rawShared : '')
      : (isUma && rawShared && rawShared !== '--'
          ? rawShared
          : (rawDedicated && rawDedicated !== '--' ? rawDedicated : (rawShared && rawShared !== '--' ? rawShared : '')));
    const usedText = String(gpu?.memoryUsedText || '').trim();
    const hasUsed = Boolean(active && usedText && usedText !== '--');
    if (hasUsed && totalText) return `${usedText} / ${totalText}`;
    if (hasUsed) return usedText;
    return totalText || '--';
  }

  function resolveLiveGpuTelemetry(gpu, idx = 0) {
    const isNpu = isNpuDevice(gpu);
    const vm = appCtx.getVm();
    const liveTel = appCtx.serverAdapter.isLive ? vm?.telemetry : null;
    if (appCtx.serverAdapter.isLive) {
      const cardKey = gpu?.key || gpu?.instanceId || gpu?.id || '';
      const perCard = gpu?.telemetry
        || (cardKey && liveTel?.gpuByKey ? liveTel.gpuByKey[cardKey] : null)
        || (Array.isArray(liveTel?.gpuList) ? liveTel.gpuList[idx] : null);
      const src = perCard || (idx === 0 ? liveTel : null);
      if (src && (Array.isArray(src.gpu3dHistory) || Array.isArray(src.gpuHistory) || Array.isArray(src.pts3d) || Array.isArray(src.ptsCompute) || Array.isArray(src.gpuComputeHistory))) {
        const ptsCompute = (src.ptsCompute || src.gpuComputeHistory || []).slice(-60);
        const pts3d = (src.pts3d || src.gpu3dHistory || src.gpuHistory || []).slice(-60);
        const ptsCopy = (src.ptsCopy || src.gpuCopyHistory || []).slice(-60);
        const ptsEnc = (src.ptsEnc || src.gpuEncHistory || []).slice(-60);
        const ptsDec = (src.ptsDec || src.gpuDecHistory || []).slice(-60);
        const pComp = ptsCompute.length ? Number(src.computePct ?? src.gpuComputePct ?? ptsCompute.at(-1)) : null;
        const p3d = pts3d.length ? Number(src.pct3d ?? src.gpu3dPct ?? pts3d.at(-1)) : null;
        const pCopy = ptsCopy.length ? Number(src.copyPct ?? ptsCopy.at(-1)) : null;
        const pEnc = ptsEnc.length ? Number(src.encPct ?? ptsEnc.at(-1)) : null;
        const pDec = ptsDec.length ? Number(src.decPct ?? ptsDec.at(-1)) : null;
        const engineBound = src.engineBound !== false && gpu?.engineBound !== false;
        const nums = isNpu ? [pComp] : [p3d, pCopy, pEnc, pDec];
        const validNums = nums.filter((v) => v !== null && Number.isFinite(v));
        const peakPct = validNums.length ? Math.max(...validNums) : null;
        return {
          sampled: validNums.length > 0,
          engineBound,
          pct: peakPct,
          pct3d: p3d,
          pctCopy: pCopy,
          pctEnc: pEnc,
          pctDec: pDec,
          ptsCompute,
          pts3d,
          ptsCopy,
          ptsEnc,
          ptsDec
        };
      }
      return {
        sampled: false,
        engineBound: gpu?.engineBound !== false,
        pct: null,
        pct3d: null,
        pctCopy: null,
        pctEnc: null,
        pctDec: null,
        ptsCompute: [],
        pts3d: [],
        ptsCopy: [],
        ptsEnc: [],
        ptsDec: []
      };
    }
    if (isNpu) {
      return {
        sampled: true,
        engineBound: true,
        pct: 12.0,
        pct3d: 12.0,
        pctCopy: 0,
        pctEnc: 0,
        pctDec: 0,
        ptsCompute: [6, 10, 14, 11, 13, 12],
        pts3d: [6, 10, 14, 11, 13, 12],
        ptsCopy: [0, 0, 0, 0, 0, 0],
        ptsEnc: [0, 0, 0, 0, 0, 0],
        ptsDec: [0, 0, 0, 0, 0, 0]
      };
    }
    const p3d = idx === 0 ? 18.0 : 6.0;
    return {
      sampled: true,
      engineBound: true,
      pct: p3d,
      pct3d: p3d,
      pctCopy: 4.0,
      pctEnc: 0,
      pctDec: 6.0,
      ptsCompute: [0, 0, 0, 0, 0, 0],
      pts3d: [10, 14, 22, 16, 19, 18],
      ptsCopy: [2, 3, 5, 4, 4, 4],
      ptsEnc: [0, 0, 0, 0, 0, 0],
      ptsDec: [3, 5, 8, 6, 7, 6]
    };
  }

  function buildGpuCanvasHtml(gpu, vm, chartHeight = 82, gpuIdx = 0, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    if (!gpu) {
      return `<div class="dt-kv-grid is-title-first"><div class="dt-kv-item is-wide"><span class="dt-kv-title">GPU</span><span class="dt-kv-state">${t('未分配 GPU')}</span></div></div>`;
    }
    const isNpu = isNpuDevice(gpu);
    const active = Boolean(vm && vm.running);
    const live = resolveLiveGpuTelemetry(gpu, gpuIdx);
    const cOpts = { ...resolveOverviewChartColors('gpu', accentMode), disabled: active && live.engineBound === false, gridCols: 6 };
    const manuText = normalizeGpuVendorText(gpu.manu);
    const vendorText = normalizeGpuVendorText(gpu.vendor);
    const drvText = gpu.driverVersion || '--';
    const instText = gpu.instanceId || '--';
    const memoryTitle = isNpu ? t('共享内存') : t('显存');
    const memoryValue = formatMergedGpuMemory(gpu, active);
    const fmtPct1 = (v) => (v === null || v === undefined || !Number.isFinite(Number(v)) ? '--' : `${Number(v).toFixed(1)}%`);
    const chartsHtml = isNpu
      ? `
      <div class="gpu-charts-grid is-npu-single">
        ${createUsageChartHtml(t('计算'), active, fmtPct1(live.pct), live.ptsCompute || live.pts3d, true, chartHeight, null, cOpts)}
      </div>
    `
      : `
      <div class="gpu-charts-grid">
        ${createUsageChartHtml(t('3D 渲染'), active, fmtPct1(live.pct3d ?? live.pct), live.pts3d, true, chartHeight, null, cOpts)}
        ${createUsageChartHtml(t('数据复制'), active, fmtPct1(live.pctCopy), live.ptsCopy, true, chartHeight, null, cOpts)}
        ${createUsageChartHtml(t('视频编码'), active, fmtPct1(live.pctEnc), live.ptsEnc, true, chartHeight, null, cOpts)}
        ${createUsageChartHtml(t('视频解码'), active, fmtPct1(live.pctDec), live.ptsDec, true, chartHeight, null, cOpts)}
      </div>
    `;
    const kvItems = [
      renderTitleFirstKvItemHtml({
        title: t('芯片厂商'),
        stateText: manuText
      }),
      renderTitleFirstKvItemHtml({
        title: t('板卡厂商'),
        stateText: vendorText
      }),
      renderTitleFirstKvItemHtml({
        title: t('驱动版本'),
        stateText: drvText
      }),
      renderTitleFirstKvItemHtml({
        title: memoryTitle,
        stateText: memoryValue
      }),
      renderTitleFirstKvItemHtml({
        title: t('设备实例路径'),
        stateText: instText,
        wide: true
      })
    ];
    return `
      ${chartsHtml}
      <div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>
    `;
  }

  const MANUAL_DIFF_DEMO_PRESET = {
    title: 'win11_dev_diff.vhdx',
    vhdFormat: tk('VHDX 差异'),
    vhdType: 'Differencing',
    diffDepth: 1,
    parentPath: 'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx',
    basePath: 'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx',
    path: 'D:\\Hyper-V\\VMs\\win11_dev_diff.vhdx',
    fileSizeText: '4.2 GB',
    capacityText: '128 GB',
    ratio: 4.2 / 128
  };

  function resolveDiskHierarchyInfo(disk, isDifferencing) {
    const pathVal = String(disk?.path || '');
    const fileFromPath = pathVal ? pathVal.split(/[\\/]/).pop() : '';
    const rawTitle = String(disk?.title || fileFromPath || t('磁盘'));
    const parentPath = isDifferencing ? String(disk?.parentPath || '') : '';
    const basePath = isDifferencing ? String(disk?.basePath || '') : '';
    const rawDepth = Number(disk?.diffDepth);
    const diffDepth = isDifferencing && Number.isFinite(rawDepth) && rawDepth > 0
      ? Math.round(rawDepth)
      : 0;
    const nameCandidate = fileFromPath || rawTitle;
    const avhdMatch = nameCandidate.match(
      /^(.+)_[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.(avhdx|avhd)$/i
    );
    const isCheckpointAvhd = /\.(avhdx|avhd)$/i.test(nameCandidate);
    const baseFromPath = basePath ? basePath.split(/[\\/]/).pop() : '';
    const restoredAvhdName = avhdMatch
      ? `${avhdMatch[1]}.${avhdMatch[2].toLowerCase() === 'avhd' ? 'vhd' : 'vhdx'}`
      : '';
    const title = isDifferencing && isCheckpointAvhd ? baseFromPath || restoredAvhdName || rawTitle : rawTitle;
    return { title, rawTitle, parentPath, basePath, diffDepth, isCheckpointAvhd };
  }

  function resolveNonVirtualDiskViewModel(disk, idx, vm, slot) {
    if (!disk) return null;
    const isLive = appCtx.serverAdapter.isLive;
    const readPts = Array.isArray(disk.readPts) && disk.readPts.length >= 2 ? disk.readPts.slice(-60) : null;
    const writePts = Array.isArray(disk.writePts) && disk.writePts.length >= 2 ? disk.writePts.slice(-60) : null;
    if (disk.driveType === 'DvdDrive') {
      const isPhysCd = disk.diskType === 'Physical';
      const hasMedia = isPhysCd || Boolean(disk.hasIsoMedia && disk.path);
      const title = hasMedia ? (disk.title || t('ISO 镜像')) : t('虚拟光驱');
      const capText = hasMedia && disk.capacityText && disk.capacityText !== '--' ? disk.capacityText : hasMedia ? t('已挂载') : t('未挂载');
      const readRate = vm.running && hasMedia
        ? (isLive ? (disk.readRate || '0 B/s') : (disk.readRate && disk.readRate !== '0 B/s' ? disk.readRate : '6.4 MB/s'))
        : '0 B/s';
      return {
        isPhysical: isPhysCd,
        isIso: true,
        hasMedia,
        isDifferencing: false,
        isCheckpointAvhd: false,
        isStale: false,
        icon: '&#xE958;',
        slot,
        diskNumber: disk.diskNumber,
        serialNumber: disk.serialNumber || '',
        sourceState: isPhysCd ? t('物理光驱') : t('虚拟光驱'),
        rightTitle: isPhysCd ? t('序列号') : '',
        rightState: isPhysCd ? (disk.serialNumber || '--') : '',
        rightCopy: isPhysCd ? (disk.serialNumber || '') : '',
        title,
        rawTitle: title,
        fileSizeText: disk.fileSizeText && disk.fileSizeText !== '--' ? disk.fileSizeText : capText,
        capacityText: capText,
        pctText: hasMedia ? t('只读') : t('空'),
        headerReading: hasMedia ? capText : '',
        railStat: vm.running && hasMedia ? tf('读 {0} 写 0 B/s', readRate) : '',
        railTip: disk.path || '',
        readRate,
        writeRate: '0 B/s',
        readIops: disk.readIops ?? 0,
        writeIops: 0,
        readPts: readPts || (isLive ? [] : (hasMedia ? [8, 16, 12, 22, 18, 14] : [])),
        writePts: [],
        diskTypeState: '',
        parentPath: '',
        basePath: '',
        diffDepth: 0,
        pathTitle: t('路径'),
        pathText: disk.path || t('未挂载'),
        pathCopy: disk.path || ''
      };
    }
    if (disk.diskType === 'Physical' || disk.physicalInfo) {
      const p = disk.physicalInfo || {};
      const isStale = Boolean(disk.isPassthroughStale);
      const diskNum = p.diskNumber ?? disk.diskNumber ?? idx;
      const physPath = disk.path || `\\\\.\\PhysicalDrive${diskNum}`;
      const capText = disk.capacityText || p.capacityText || '--';
      const serialNum = p.serialNumber || disk.serialNumber || '--';
      const readRate = vm.running ? (disk.readRate && disk.readRate !== '0 B/s' ? disk.readRate : p.readRate || '0 B/s') : '0 B/s';
      const writeRate = vm.running ? (disk.writeRate && disk.writeRate !== '0 B/s' ? disk.writeRate : p.writeRate || '0 B/s') : '0 B/s';
      const title = isStale ? `PhysicalDrive${diskNum}` : (p.model || disk.title || `PhysicalDrive${diskNum}`);
      return {
        isPhysical: true,
        isIso: false,
        isDifferencing: false,
        isCheckpointAvhd: false,
        isStale,
        icon: '&#xEDA2;',
        slot,
        diskNumber: diskNum,
        serialNumber: serialNum,
        sourceState: isStale ? t('物理磁盘（脱机）') : t('物理磁盘'),
        rightTitle: t('序列号'),
        rightState: serialNum,
        rightCopy: serialNum === '--' ? '' : serialNum,
        title,
        rawTitle: title,
        fileSizeText: capText,
        capacityText: capText,
        pctText: '100%',
        headerReading: isStale ? t('已脱机') : capText,
        railStat: isStale ? t('已脱机') : vm.running ? tf('读 {0} 写 {1}', readRate, writeRate) : '',
        railTip: `${title}\n${physPath}`,
        readRate,
        writeRate,
        readIops: disk.readIops ?? p.readIops ?? 0,
        writeIops: disk.writeIops ?? p.writeIops ?? 0,
        readPts: readPts || (isLive ? [] : [14, 28, 22, 36, 26, 30]),
        writePts: writePts || (isLive ? [] : [8, 14, 10, 18, 12, 16]),
        diskTypeState: isStale ? t('物理直通（脱机）') : t('物理直通'),
        parentPath: '',
        basePath: '',
        diffDepth: 0,
        pathTitle: t('路径'),
        pathText: physPath,
        pathCopy: isStale ? '' : physPath
      };
    }
    return null;
  }

  function resolveDiskViewModel(disk, idx, vm) {
    if (!disk) {
      return {
        isPhysical: false,
        isIso: false,
        isDifferencing: false,
        isStale: false,
        icon: '&#xEDA2;',
        slot: `SCSI 0:${idx}`,
        sourceState: t('虚拟磁盘'),
        rightTitle: t('类型'),
        rightState: '--',
        rightCopy: '',
        title: t('暂无磁盘'),
        fileSizeText: '--',
        capacityText: '--',
        ratio: 0,
        pctText: '0%',
        headerReading: '--',
        railStat: '',
        railTip: '',
        readRate: '0 B/s',
        writeRate: '0 B/s',
        readIops: 0,
        writeIops: 0,
        readPts: [0, 0],
        writePts: [0, 0],
        diskFormatState: 'VHDX',
        diskTypeState: '--',
        parentPath: '',
        pathTitle: t('路径'),
        pathText: t('未配置'),
        pathCopy: ''
      };
    }

    const slot = disk.controllerLoc || `SCSI 0:${idx}`;
    const mode = appCtx.serverAdapter.isLive ? 'live' : idx === 0 ? appCtx.state.diskPreviewMode : 'virtual';

    if (mode === 'live') {
      const nonVirtLive = resolveNonVirtualDiskViewModel(disk, idx, vm, slot);
      if (nonVirtLive) return nonVirtLive;

      const hasDiskRateSample = Boolean(disk.readRate || disk.writeRate);
      const readRate = vm.running ? (disk.readRate || '--') : '0 B/s';
      const writeRate = vm.running ? (disk.writeRate || '--') : '0 B/s';
      const readPts = Array.isArray(disk.readPts) && disk.readPts.length >= 2 ? disk.readPts.slice(-60) : [];
      const writePts = Array.isArray(disk.writePts) && disk.writePts.length >= 2 ? disk.writePts.slice(-60) : [];

      const rawType = String(disk.vhdType || disk.vhdFormat || disk.subtitle || 'Dynamic');
      const isFixed = rawType === 'Fixed' || rawType.includes('固定');
      const isCheckpointFile = /\.(avhdx|avhd)$/i.test(disk.path || disk.title || '');
      const isDiff =
        !isFixed &&
        (rawType === 'Differencing' ||
          Boolean(disk.parentPath) ||
          isCheckpointFile ||
          rawType.includes('差异') ||
          rawType.includes('差分'));
      const hier = resolveDiskHierarchyInfo(disk, isDiff);
      const diskTypeState = isFixed ? t('固定大小') : isDiff ? t('差异') : t('动态扩展');
      const ext = (disk.path || '').toLowerCase().endsWith('.vhd') ? 'VHD' : 'VHDX';
      const fileSizeText = disk.fileSizeText || disk.capacityText;
      const capacityText = disk.capacityText;
      const fBytes = Number(disk.fileSizeBytes);
      const cBytes = Number(disk.capacityBytes);
      const ratio = Number.isFinite(fBytes) && Number.isFinite(cBytes) && cBytes > 0
        ? Math.max(0, Math.min(1, fBytes / cBytes))
        : (Number.isFinite(disk.ratio) ? disk.ratio : (isFixed ? 1 : 0));
      const pctNum = ratio * 100;
      const pctText = `${pctNum < 1 && pctNum > 0 ? pctNum.toFixed(1) : Math.round(pctNum)}%`;
      return {
        isPhysical: false,
        isIso: false,
        isDifferencing: isDiff,
        isCheckpointAvhd: hier.isCheckpointAvhd,
        isStale: false,
        icon: '&#xEDA2;',
        slot,
        sourceState: t('虚拟磁盘'),
        rightTitle: t('类型'),
        rightState: diskTypeState,
        rightCopy: '',
        title: hier.title,
        rawTitle: hier.rawTitle,
        fileSizeText,
        capacityText,
        ratio,
        pctText,
        headerReading: `${fileSizeText} / ${capacityText}`,
        railStat: vm.running ? (hasDiskRateSample ? tf('读 {0} 写 {1}', readRate, writeRate) : '--') : '',
        railTip: disk.path || '',
        readRate,
        writeRate,
        readIops: disk.readIops ?? 0,
        writeIops: disk.writeIops ?? 0,
        readPts,
        writePts,
        diskFormatState: ext,
        diskTypeState,
        diffDepth: hier.diffDepth,
        parentPath: hier.parentPath,
        basePath: hier.basePath,
        pathTitle: t('路径'),
        pathText: disk.path || '--',
        pathCopy: disk.path || ''
      };
    }

    if (mode === 'physical-cd') {
      const cdModel = 'ASUS BW-16D1HT Blu-ray Drive';
      const cdPath = '\\\\.\\CDROM0';
      const cdSerial = 'ASUS-BW16D1HT-882A';
      const readRate = '8.2 MB/s';
      const writeRate = '0 KB/s';
      return {
        isPhysical: true,
        isIso: true,
        isDifferencing: false,
        isStale: false,
        icon: '&#xE958;',
        slot,
        diskNumber: 0,
        serialNumber: cdSerial,
        sourceState: t('物理光驱'),
        rightTitle: t('序列号'),
        rightState: cdSerial,
        rightCopy: cdSerial,
        title: cdModel,
        fileSizeText: '4.7 GB',
        capacityText: '4.7 GB',
        pctText: '100%',
        headerReading: '4.7 GB',
        railStat: vm.running ? tf('读 {0} 写 {1}', readRate, writeRate) : '',
        railTip: `${cdModel}\n${cdPath}`,
        readRate,
        writeRate,
        readIops: 120,
        writeIops: 0,
        readPts: [6, 14, 18, 12, 16, 14],
        writePts: [0, 0, 0, 0, 0, 0],
        parentPath: '',
        pathTitle: t('路径'),
        pathText: cdPath,
        pathCopy: cdPath
      };
    }

    if (mode === 'physical' || mode === 'stale') {
      const p = disk.physicalInfo || {
        model: 'WDC SN850X 1000GB',
        diskNumber: 2,
        serialNumber: 'WD-WCC6Y4K8921A',
        capacityText: '1.0 TB',
        readRate: '24.6 MB/s',
        writeRate: '8.4 MB/s',
        readIops: 410,
        writeIops: 96
      };
      const isStale = mode === 'stale';
      const physPath = `\\\\.\\PhysicalDrive${p.diskNumber}`;
      return {
        isPhysical: true,
        isIso: false,
        isDifferencing: false,
        isStale,
        icon: '&#xEDA2;',
        slot,
        diskNumber: p.diskNumber,
        serialNumber: p.serialNumber,
        sourceState: isStale ? t('物理磁盘（脱机）') : t('物理磁盘'),
        rightTitle: t('序列号'),
        rightState: p.serialNumber,
        rightCopy: p.serialNumber,
        title: isStale ? `PhysicalDrive${p.diskNumber}` : p.model,
        fileSizeText: p.capacityText,
        capacityText: p.capacityText,
        pctText: '100%',
        headerReading: isStale ? t('已脱机') : p.capacityText,
        railStat: isStale ? t('已脱机') : vm.running ? tf('读 {0} 写 {1}', p.readRate, p.writeRate) : '',
        railTip: `${p.model}\n${physPath}`,
        readRate: p.readRate,
        writeRate: p.writeRate,
        readIops: p.readIops,
        writeIops: p.writeIops,
        readPts: [14, 28, 22, 36, 26, 30],
        writePts: [8, 14, 10, 18, 12, 16],
        diskTypeState: isStale ? t('物理直通（脱机）') : t('物理直通'),
        parentPath: '',
        pathTitle: t('路径'),
        pathText: physPath,
        pathCopy: isStale ? '' : physPath
      };
    }

    if (mode === 'iso') {
      const isoName = 'Win11_24H2_Chinese_Simplified_x64.iso';
      const isoPath = 'E:\\ISO\\Win11_24H2_Chinese_Simplified_x64.iso';
      const isoSize = '5.4 GB';
      const readRate = '12.4 MB/s';
      const writeRate = '0 KB/s';
      return {
        isPhysical: false,
        isIso: true,
        isDifferencing: false,
        isStale: false,
        icon: '&#xE958;',
        slot,
        sourceState: t('虚拟光驱'),
        rightTitle: '',
        rightState: '',
        rightCopy: '',
        title: isoName,
        fileSizeText: isoSize,
        capacityText: isoSize,
        pctText: t('只读'),
        headerReading: isoSize,
        railStat: vm.running ? tf('读 {0} 写 {1}', readRate, writeRate) : '',
        railTip: `${isoName}\n${isoPath}`,
        readRate,
        writeRate,
        readIops: 280,
        writeIops: 0,
        readPts: [10, 24, 32, 18, 26, 22],
        writePts: [0, 0, 0, 0, 0, 0],
        diskTypeState: '',
        parentPath: '',
        pathTitle: t('路径'),
        pathText: isoPath,
        pathCopy: isoPath
      };
    }

    if (mode === 'differencing') {
      const preset = MANUAL_DIFF_DEMO_PRESET;
      const hier = resolveDiskHierarchyInfo(preset, true);
      const pctText = '3.3%';
      const readRate = '3.6 MB/s';
      const writeRate = '860 KB/s';
      return {
        isPhysical: false,
        isIso: false,
        isDifferencing: true,
        isCheckpointAvhd: hier.isCheckpointAvhd,
        isStale: false,
        icon: '&#xEDA2;',
        slot,
        sourceState: t('虚拟磁盘'),
        rightTitle: t('类型'),
        rightState: t('差异'),
        rightCopy: '',
        title: hier.title,
        rawTitle: hier.rawTitle,
        fileSizeText: preset.fileSizeText,
        capacityText: preset.capacityText,
        ratio: preset.ratio,
        pctText,
        headerReading: `${preset.fileSizeText} / ${preset.capacityText}`,
        railStat: vm.running ? tf('读 {0} 写 {1}', readRate, writeRate) : '',
        railTip: `${hier.title}\n${preset.path}`,
        readRate,
        writeRate,
        readIops: 186,
        writeIops: 64,
        readPts: [12, 22, 16, 28, 19, 21],
        writePts: [6, 12, 9, 15, 11, 10],
        diskFormatState: 'VHDX',
        diskTypeState: t('差异'),
        diffDepth: hier.diffDepth,
        parentPath: hier.parentPath,
        basePath: hier.basePath,
        pathTitle: t('路径'),
        pathText: preset.path,
        pathCopy: preset.path
      };
    }

    const forceFixed = mode === 'fixed';
    const effDisk = disk;
    if (!forceFixed) {
      const nonVirtDemo = resolveNonVirtualDiskViewModel(effDisk, idx, vm, slot);
      if (nonVirtDemo) return nonVirtDemo;
    }
    const rawType = forceFixed ? t('固定大小') : effDisk.vhdType || effDisk.vhdFormat || effDisk.subtitle || t('动态扩展');
    const isFixed = forceFixed || rawType === 'Fixed' || rawType.includes('固定');
    const isCheckpointFile = /\.(avhdx|avhd)$/i.test(effDisk.path || effDisk.title || '');
    const isDiff =
      !isFixed &&
      (rawType === 'Differencing' ||
        Boolean(effDisk.parentPath) ||
        isCheckpointFile ||
        rawType.includes('差异') ||
        rawType.includes('差分'));
    const hier = resolveDiskHierarchyInfo(effDisk, isDiff);
    const diskTypeState = isFixed ? t('固定大小') : isDiff ? t('差异') : t('动态扩展');
    const ext = (effDisk.path || '').toLowerCase().endsWith('.vhd') ? 'VHD' : 'VHDX';
    const fileSizeText = isFixed ? effDisk.capacityText : effDisk.fileSizeText;
    const capacityText = effDisk.capacityText;
    const ratio = isFixed ? 1 : effDisk.ratio || 0;
    const pctNum = ratio * 100;
    const pctText = `${pctNum < 1 && pctNum > 0 ? pctNum.toFixed(1) : Math.round(pctNum)}%`;
    const readRate = effDisk.readRate || '1.2 MB/s';
    const writeRate = effDisk.writeRate || '420 KB/s';

    return {
      isPhysical: false,
      isIso: false,
      isDifferencing: isDiff,
      isCheckpointAvhd: hier.isCheckpointAvhd,
      isStale: false,
      icon: '&#xEDA2;',
      slot,
      sourceState: t('虚拟磁盘'),
      rightTitle: t('类型'),
      rightState: diskTypeState,
      rightCopy: '',
      title: hier.title,
      rawTitle: hier.rawTitle,
      fileSizeText,
      capacityText,
      ratio,
      pctText,
      headerReading: `${fileSizeText} / ${capacityText}`,
      railStat: vm.running ? tf('读 {0} 写 {1}', readRate, writeRate) : '',
      railTip: `${hier.title}\n${effDisk.path}`,
      readRate,
      writeRate,
      readIops: effDisk.readIops ?? 142,
      writeIops: effDisk.writeIops ?? 38,
      readPts: [8, 18, 12, 24, 15, 14],
      writePts: [4, 9, 6, 12, 8, 7],
      diskFormatState: ext,
      diskTypeState,
      diffDepth: hier.diffDepth,
      parentPath: hier.parentPath,
      basePath: hier.basePath,
      pathTitle: t('路径'),
      pathText: effDisk.path,
      pathCopy: effDisk.path
    };
  }

  function renderTitleFirstKvItemHtml({
    title,
    stateText,
    titleTip = '',
    cardTip = '',
    caution = false,
    wide = false,
    revealVal = ''
  }) {
    const itemCls = wide ? 'dt-kv-item is-wide' : 'dt-kv-item';
    const stateCls = caution ? 'dt-kv-state is-caution' : 'dt-kv-state';
    const safeReveal = revealVal ? appCtx.escapeHtmlText(revealVal) : '';
    const safeTitle = appCtx.escapeHtmlText(title);
    const safeState = appCtx.escapeHtmlText(stateText);
    const safeTip = appCtx.escapeHtmlText(titleTip || stateText);
    const cardTitleAttr = cardTip ? ` title="${appCtx.escapeHtmlText(cardTip)}"` : '';
    const revealBtn = safeReveal
      ? `<button class="dt-kv-head-copy" data-reveal="${safeReveal}" title="${tf('打开所在文件夹：{0}', safeReveal)}" type="button"><span class="fi" style="font-size:11.5px;">&#xE838;</span></button>`
      : '';
    const headActions = revealBtn ? `<span class="dt-kv-head-actions">${revealBtn}</span>` : '';
    const stateEl = `<span class="${stateCls}" title="${safeTip}">${safeState}</span>`;
    return `
      <div class="${itemCls}"${cardTitleAttr}>
        <div class="dt-kv-head">
          <span class="dt-kv-title">${safeTitle}</span>
          ${headActions}
        </div>
        ${stateEl}
      </div>
    `;
  }

  const DISK_CAP_EDGE_CLASS = {
    'header-edge': '',
    'header-edge-6': 'is-edge-6',
    'header-edge-8': 'is-edge-8'
  };

  function getDiskCapacityMeta(info) {
    if (!info || info.isIso || info.isPhysical) return { show: false };
    const ratioNum = Number.isFinite(info.ratio) ? Math.max(0, Math.min(1, info.ratio)) : 0;
    const ratioPct = ratioNum * 100;
    const fillStyle =
      ratioNum <= 0 ? 'width:0%;' : `width:${ratioPct.toFixed(1)}%;min-width:6px;`;
    const pctLabel = info.pctText || `${ratioPct.toFixed(1)}%`;
    const tooltip = tf('文件占用 {0}，容量 {1}', info.fileSizeText, info.capacityText);
    return { show: true, ratioPct, fillStyle, pctLabel, tooltip };
  }

  function buildDiskCanvasHtml(disk, idx, vm, chartHeight = 136, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    const info = resolveDiskViewModel(disk, idx, vm);
    const active = vm.running && !info.isStale;
    const cOpts = resolveOverviewChartColors('disk', accentMode);
    const depthLabel = info.isDifferencing && info.diffDepth > 0 ? tf('第 {0} 层', info.diffDepth) : '';
    const depthTip = depthLabel ? tf('差异链深度第 {0} 层', info.diffDepth) : '';

    const kvItems = [
      renderTitleFirstKvItemHtml({
        title: t('介质'),
        stateText: info.sourceState,
        caution: info.isStale
      })
    ];

    if (info.rightTitle) {
      const typeStateText =
        info.isDifferencing && depthLabel ? tf('{0}（{1}）', info.rightState, depthLabel) : info.rightState;
      const fullCardTip = depthTip ? tf('{0}，{1}', typeStateText, depthTip) : '';
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.rightTitle,
          stateText: typeStateText,
          titleTip: fullCardTip || typeStateText,
          cardTip: fullCardTip
        })
      );
    }

    if (info.isDifferencing && !info.isStale && !info.isPhysical && !info.isIso && info.parentPath) {
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: t('父盘路径'),
          stateText: info.parentPath,
          revealVal: info.parentPath,
          wide: true
        })
      );
    }

    // 路径始终独占最底下一整行 (wide: true)
    kvItems.push(
      renderTitleFirstKvItemHtml({
        title: info.pathTitle,
        stateText: info.pathText,
        revealVal: !info.isPhysical && info.pathCopy ? info.pathCopy : '',
        wide: true
      })
    );

    const cap = getDiskCapacityMeta(info);
    const capMode = appCtx.state.diskCapLayout || 'header-edge-6';
    let capacityBarHtml = '';
    if (cap.show && !(capMode in DISK_CAP_EDGE_CLASS)) {
      if (capMode === 'bar-only') {
        capacityBarHtml = `
          <div class="storage-capacity-meter is-slim" style="margin:2px 0 0 0;" title="${appCtx.escapeHtmlText(cap.tooltip)}">
            <div class="storage-capacity-fill" style="${cap.fillStyle}"></div>
          </div>
        `;
      } else {
        capacityBarHtml = `
          <div class="storage-cap-inline" title="${appCtx.escapeHtmlText(cap.tooltip)}">
            <div class="storage-capacity-meter is-slim">
              <div class="storage-capacity-fill" style="${cap.fillStyle}"></div>
            </div>
            <span class="storage-cap-pct">${appCtx.escapeHtmlText(cap.pctLabel)}</span>
          </div>
        `;
      }
    }

    const chartsHtml =
      info.isIso && info.hasMedia === false
        ? ''
        : info.isIso && appCtx.state.isoChartMode === 'single'
          ? createUsageChartHtml(t('读取'), active, info.readRate, info.readPts, false, chartHeight, null, cOpts)
          : `
            <div class="transfer-charts-grid">
              ${createUsageChartHtml(t('读取'), active, info.readRate, info.readPts, false, chartHeight, null, cOpts)}
              ${createUsageChartHtml(t('写入'), active && !info.isIso, info.writeRate, info.writePts, false, chartHeight, null, cOpts)}
            </div>
          `;

    return `
      ${capacityBarHtml}
      ${chartsHtml}
      <div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>
    `;
  }

  function formatMacAddress(raw = '') {
    const clean = String(raw).replace(/[^0-9a-fA-F]/g, '').toUpperCase();
    if (clean.length === 12) {
      return clean.match(/.{1,2}/g).join(':');
    }
    return String(raw || '').trim() || '--';
  }

  function resolveNetViewModel(net, vm = appCtx.getVm()) {
    const isRunning = Boolean(vm && vm.running);
    if (appCtx.serverAdapter.isLive) {
      if (!net) {
        return {
          isConnected: false,
          switchName: '',
          switchType: '--',
          macAddress: '--',
          macMode: '--',
          ipv4List: [],
          ipv6List: [],
          vlanText: t('未启用'),
          sendRate: '--',
          recvRate: '--',
          sendPts: [],
          recvPts: [],
          activeChart: false,
          railSub: t('未连接'),
          railStat: '',
          headerTitle: t('未连接'),
          headerReading: ''
        };
      }
      const rawSub = String(net.subtitle || '').trim();
      const isConn = Boolean(net.isConnected && rawSub);
      const sName = isConn ? rawSub : '';
      const macAddr = net.mac ? formatMacAddress(net.mac) : '--';
      const macMod = net.isStaticMac ? t('静态') : t('动态');
      const rawIps = Array.isArray(net.ips) ? net.ips.filter(Boolean) : [];
      const ipv4s = isRunning ? rawIps.filter((x) => !x.includes(':')) : [];
      if (isRunning && !ipv4s.length && net.ipv4 && net.ipv4 !== '--') ipv4s.push(...[].concat(net.ipv4).filter(Boolean));
      const ipv6s = isRunning ? rawIps.filter((x) => x.includes(':')) : [];
      if (isRunning && !ipv6s.length && net.ipv6) ipv6s.push(...[].concat(net.ipv6).filter(Boolean));
      const sRate = isRunning ? net.sendRate || net.txRate || '--' : '--';
      const rRate = isRunning ? net.recvRate || net.rxRate || '--' : '--';
      const sPts = Array.isArray(net.sendPts) ? net.sendPts.slice(-60) : [];
      const rPts = Array.isArray(net.recvPts) ? net.recvPts.slice(-60) : [];
      const act = isRunning && isConn;
      const hasRate = sRate !== '--' || rRate !== '--';
      const hMode = appCtx.state.netHeaderMode || 'switch-ip';
      const hTitle = hMode === 'adapter-switch' ? net.title || t('网络适配器') : isConn ? sName : t('未连接');
      const hReading = hMode === 'adapter-switch' ? (isConn ? sName : t('未连接')) : '';
      return {
        isConnected: isConn,
        switchName: sName,
        switchType: isConn ? net.switchType || t('虚拟交换机') : '--',
        macAddress: macAddr,
        macMode: macMod,
        ipv4List: ipv4s,
        ipv6List: ipv6s,
        vlanText: net.vlanText || t('未启用'),
        sendRate: sRate,
        recvRate: rRate,
        sendPts: sPts,
        recvPts: rPts,
        activeChart: act, scale: networkScale(net),
        railSub: isConn ? sName : t('未连接'),
        railStat: act ? (hasRate ? tf('发 {0} 收 {1}', sRate, rRate) : '--') : '',
        headerTitle: hTitle,
        headerReading: hReading
      };
    }

    const mode = appCtx.state.netPreviewMode || 'connected';
    let isConnected = true;
    let switchName = (net && net.subtitle) || 'Default Switch';
    let switchType = 'NAT';
    let macAddress = formatMacAddress((net && net.mac) || '00:15:5D:01:2A:0B');
    let macMode = t('动态');
    let ipv4List = isRunning ? [(net && net.ipv4) || vm.ipWhenRunning || '172.24.118.94'] : [];
    let ipv6List = isRunning
      ? ['fd00:172:24::94', (net && net.ipv6) || vm.ipv6WhenRunning || 'fe80::215:5dff:fe01:2a0b']
      : [];
    let vlanText = t('未启用');
    let sendRate = isRunning ? (net && net.txRate) || '48 KB/s' : '0 KB/s';
    let recvRate = isRunning ? (net && net.rxRate) || '1.2 MB/s' : '0 KB/s';
    let sendPts = [10, 14, 12, 18, 15, 13];
    let recvPts = [16, 28, 22, 38, 30, 26];

    if (mode === 'bridge') {
      switchName = 'External-LAN';
      switchType = t('外部桥接');
      macAddress = '00:15:5D:01:2A:0B';
      macMode = t('静态');
      ipv4List = isRunning ? ['192.168.1.128'] : [];
      ipv6List = isRunning
        ? ['240e:3b0:1280:1::128', '240e:3b0:1280:1:8c4a:91ff:fe2b:41a0', 'fe80::215:5dff:fe01:2a0b']
        : [];
      vlanText = 'VLAN 20';
      sendRate = isRunning ? '860 KB/s' : '0 KB/s';
      recvRate = isRunning ? '14.5 MB/s' : '0 KB/s';
      sendPts = [18, 26, 22, 34, 28, 24];
      recvPts = [28, 46, 38, 62, 52, 48];
    } else if (mode === 'disconnected') {
      isConnected = false;
      switchName = '';
      switchType = '--';
      macAddress = '00:15:5D:01:2A:0B';
      macMode = t('动态');
      ipv4List = [];
      ipv6List = [];
      vlanText = t('未启用');
      sendRate = '0 KB/s';
      recvRate = '0 KB/s';
      sendPts = [6, 6, 6, 6, 6, 6];
      recvPts = [6, 6, 6, 6, 6, 6];
    }

    const activeChart = isRunning && isConnected;
    const railSub = isConnected ? switchName : t('未连接');
    const railStat = activeChart ? tf('发 {0} 收 {1}', sendRate, recvRate) : '';
    const headerMode = appCtx.state.netHeaderMode || 'switch-ip';
    const headerTitle =
      headerMode === 'adapter-switch' ? t('网络适配器') : isConnected ? switchName : t('未连接');
    const headerReading =
      headerMode === 'adapter-switch'
        ? isConnected
          ? switchName
          : t('未连接')
        : '';

    return {
      isConnected,
      switchName,
      switchType,
      macAddress,
      macMode,
      ipv4List,
      ipv6List,
      vlanText,
      sendRate,
      recvRate,
      sendPts,
      recvPts,
      activeChart,
      railSub,
      railStat,
      headerTitle,
      headerReading
    };
  }

  function renderNetIpKvItemHtml({ title, ipList = [], wide = false }) {
    const cls = wide ? 'dt-kv-item is-wide' : 'dt-kv-item';
    if (!ipList || ipList.length === 0) {
      return renderTitleFirstKvItemHtml({
        title,
        stateText: '--',
        wide
      });
    }
    if (ipList.length === 1) {
      const onlyIp = ipList[0];
      return renderTitleFirstKvItemHtml({
        title,
        stateText: onlyIp,
        wide
      });
    }
    const rowsHtml = ipList
      .map(
        (ip) => `
        <div class="dt-kv-multi-row">
          <span class="dt-kv-multi-val" title="${appCtx.escapeHtmlText(ip)}">${appCtx.escapeHtmlText(ip)}</span>
        </div>
      `
      )
      .join('');
    return `
      <div class="${cls}">
        <div class="dt-kv-head">
          <span class="dt-kv-title">${appCtx.escapeHtmlText(title)}</span>
        </div>
        <div class="dt-kv-multi-list">${rowsHtml}</div>
      </div>
    `;
  }

  function buildNetCanvasHtml(net, vm, chartHeight = 136, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    const info = resolveNetViewModel(net, vm);
    const cOpts = resolveOverviewChartColors('net', accentMode);
    const effectiveHeight = appCtx.state.singleChartHeight || chartHeight || 136;
    const cand = appCtx.state.netCandidate || 'a';
    const kvItems = [];

    if ( cand === 'a' ) {
      // 方案 A（推荐，2上1下同磁盘节奏）：顶部标题已是 Default Switch / 未连接
      // 左上 IPv4 地址 | 右上 MAC 地址 | 下方通栏 IPv6 地址
      kvItems.push(
        renderNetIpKvItemHtml({
          title: t('IPv4 地址'),
          ipList: info.ipv4List,
          wide: false
        }),
        renderTitleFirstKvItemHtml({
          title: t('MAC 地址'),
          stateText: info.macAddress
        }),
        renderNetIpKvItemHtml({
          title: t('IPv6 地址'),
          ipList: info.ipv6List,
          wide: true
        })
      );
    } else if (cand === 'b') {
      // 方案 B：左上 虚拟交换机（未连接时为 连接状态：未连接）| 右上 MAC 地址 + 下方 IPv4 通栏 + IPv6 通栏
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.isConnected ? t('虚拟交换机') : t('连接状态'),
          stateText: info.isConnected ? info.switchName : t('未连接')
        }),
        renderTitleFirstKvItemHtml({
          title: t('MAC 地址'),
          stateText: info.macAddress
        }),
        renderNetIpKvItemHtml({
          title: t('IPv4 地址'),
          ipList: info.ipv4List,
          wide: true
        }),
        renderNetIpKvItemHtml({
          title: t('IPv6 地址'),
          ipList: info.ipv6List,
          wide: true
        })
      );
    } else {
      // 方案 C（带 VLAN 与动态/静态 MAC）：左上 网络类型/状态 | 右上 VLAN + 左中 IPv4 | 右中 MAC + 下方 IPv6 通栏
      kvItems.push(
        renderTitleFirstKvItemHtml({
          title: info.isConnected ? t('网络模式') : t('连接状态'),
          stateText: info.isConnected ? info.switchType : t('未连接')
        }),
        renderTitleFirstKvItemHtml({
          title: 'VLAN',
          stateText: info.vlanText
        }),
        renderNetIpKvItemHtml({
          title: t('IPv4 地址'),
          ipList: info.ipv4List,
          wide: false
        }),
        renderTitleFirstKvItemHtml({
          title: t('MAC 地址'),
          stateText: `${info.macAddress} (${info.macMode})`
        }),
        renderNetIpKvItemHtml({
          title: t('IPv6 地址'),
          ipList: info.ipv6List,
          wide: true
        })
      );
    }

    return `
      <div class="transfer-charts-grid">
        ${createUsageChartHtml(t('发送'), info.activeChart, info.sendRate, info.sendPts, false, effectiveHeight, info.scale, cOpts)}
        ${createUsageChartHtml(t('接收'), info.activeChart, info.recvRate, info.recvPts, false, effectiveHeight, info.scale, cOpts)}
      </div>
      <div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>
    `;
  }

  function clampTcSelection(sel, vm, gpuAssigns) {
    if (sel.kind === 'gpu' && (!gpuAssigns.length || sel.idx >= gpuAssigns.length)) {
      return { kind: gpuAssigns.length ? 'gpu' : 'cpu', idx: 0 };
    }
    if (sel.kind === 'disk' && sel.idx >= vm.disks.length) {
      return { kind: 'disk', idx: Math.max(0, vm.disks.length - 1) };
    }
    if (sel.kind === 'net' && sel.idx >= vm.adapters.length) {
      return { kind: 'net', idx: Math.max(0, vm.adapters.length - 1) };
    }
    return sel;
  }

  function renderTcDetailCardHtml(sel, vm, gpuAssigns, telemetry, accentMode = appCtx.state.useThemeAccentForHeader !== false) {
    let icon = '&#xF58E;';
    let rotate = 90;
    let title = getCpuSummaryMeta(vm).hostCpuModel;
    let pill = '';
    let sub = '';
    let reading = telemetry.cpuPctText;
    let cfgTab = 'processor';
    let cfgDev = '';
    let cfgSec = '0';
    let cfgLabel = 'CPU';
    let diskPathTip = '';
    let bodyHtml = buildCpuCanvasHtml(vm, telemetry, 84, accentMode);

    const chartH = appCtx.state.singleChartHeight || 136;

    let headCapEdgeHtml = '';
    let headCapEdgeCls = '';

    let customIconHtml = '';
    if (sel.kind === 'mem') {
      icon = '&#xEEA0;';
      rotate = 0;
      title = t('内存');
      pill = '';
      sub = '';
      const totalMib = Math.round((Number(vm.memoryGb) || 0) * 1024);
      const usedMib = vm.running
        ? (appCtx.serverAdapter.isLive && !Number.isFinite(vm.usedMemoryGb) ? null : Math.round((Number(vm.usedMemoryGb) || 0) * 1024))
        : 0;
      reading = formatMemoryPairText(usedMib, totalMib, vm.running, true);
      cfgTab = 'memory';
      cfgSec = '0';
      cfgLabel = t('内存');
      bodyHtml = buildMemCanvasHtml(vm, telemetry, chartH, accentMode);
    } else if (sel.kind === 'gpu') {
      const gIdx = gpuAssigns[sel.idx] ? sel.idx : 0;
      const g = gpuAssigns[gIdx];
      const isNpu = isNpuDevice(g);
      const live = resolveLiveGpuTelemetry(g, gIdx);
      icon = isNpu ? '' : '&#xF211;';
      customIconHtml = isNpu ? renderNpuIconSvg(18) : '';
      rotate = 0;
      title = g ? normalizeGpuTitleText(g) : (isNpu ? t('未分配 NPU') : t('未分配 GPU'));
      pill = '';
      sub = '';
      reading = !g ? '' : vm.running ? (live.sampled ? `${Number(live.pct || 0).toFixed(1)}%` : '--') : '0%';
      cfgTab = 'devices';
      cfgDev = isNpu ? 'npu' : 'gpu';
      cfgSec = '';
      cfgLabel = isNpu ? 'NPU' : 'GPU';
      bodyHtml = buildGpuCanvasHtml(g, vm, 82, gIdx, accentMode);
    } else if (sel.kind === 'disk') {
      const diskIdx = vm.disks[sel.idx] ? sel.idx : 0;
      const d = vm.disks[diskIdx] || vm.disks[0];
      const dInfo = resolveDiskViewModel(d, diskIdx, vm);
      icon = dInfo.icon || '&#xEDA2;';
      rotate = 0;
      title = dInfo.title;
      diskPathTip = dInfo.pathCopy || (d?.path ? String(d.path) : '');
      pill = '';
      sub = '';
      reading = dInfo.headerReading;
      cfgTab = 'devices';
      cfgDev = 'storage';
      cfgSec = '';
      cfgLabel = t('存储');
      bodyHtml = buildDiskCanvasHtml(d, diskIdx, vm, chartH, accentMode);
      const cap = getDiskCapacityMeta(dInfo);
      const capMode = appCtx.state.diskCapLayout || 'header-edge-6';
      if (cap.show && capMode in DISK_CAP_EDGE_CLASS) {
        headCapEdgeCls = DISK_CAP_EDGE_CLASS[capMode];
        const energyBubblesHtml = cap.ratioPct > 0
          ? '<span class="energy-bubble"></span>'.repeat(7)
          : '';
        headCapEdgeHtml = `
          <div class="tc-head-cap-edge is-energy" title="${appCtx.escapeHtmlText(cap.tooltip)}">
            <div class="tc-head-cap-fill" style="${cap.fillStyle}">${energyBubblesHtml}</div>
          </div>
        `;
      }
    } else if (sel.kind === 'net') {
      const n = vm.adapters[sel.idx] || vm.adapters[0];
      const netInfo = resolveNetViewModel(n, vm);
      icon = '&#xE839;';
      rotate = 0;
      title = netInfo.headerTitle;
      pill = '';
      sub = '';
      reading = netInfo.headerReading;
      cfgTab = 'devices';
      cfgDev = 'network';
      cfgSec = '';
      cfgLabel = t('网络');
      bodyHtml = buildNetCanvasHtml(n, vm, chartH, accentMode);
    }

    const headColors = resolveOverviewChartColors(sel.kind, accentMode);
    const headIconColorStyle = `color:${headColors.strokeColor};`;
    const headIconBoxHtml = `<div class="tc-head-icon-box" style="${headIconColorStyle}">
      ${customIconHtml || `<span class="fi" style="${rotate ? `transform:rotate(${rotate}deg);` : ''}">${icon}</span>`}
    </div>`;
    const identitySingleLine = !sub;
    const isCpu = sel.kind === 'cpu';
    const isDisk = sel.kind === 'disk';
    const titleHtml = isCpu ? formatCpuTitleHtml(title) : appCtx.escapeHtmlText(title);
    const titleTooltip = isDisk && diskPathTip ? ` title="${appCtx.escapeHtmlText(diskPathTip)}"` : '';

    const cfgTitle = cfgLabel === 'CPU' || cfgLabel === 'GPU' || cfgLabel === 'NPU' ? tf('配置 {0}', cfgLabel) : tf('配置{0}', cfgLabel);

    return `
      <div class="tc-right-card">
        <div class="tc-canvas-head${headCapEdgeHtml ? ` has-cap-edge${headCapEdgeCls ? ` ${headCapEdgeCls}` : ''}` : ''}">
          <div class="tc-canvas-identity ${identitySingleLine ? 'is-single-line' : ''}">
            ${headIconBoxHtml}
            <div class="tc-canvas-title-wrap">
              <div class="tc-canvas-title-row">
                <span class="tc-canvas-title ${isDisk ? 'is-single-line-title' : 'is-model-title'}"${titleTooltip}>${titleHtml}</span>
                ${pill ? `<span class="tc-kind-pill">${appCtx.escapeHtmlText(pill)}</span>` : ''}
              </div>
              ${sub ? `<div class="tc-canvas-sub">${appCtx.escapeHtmlText(sub)}</div>` : ''}
            </div>
          </div>
          <div class="tc-canvas-head-right">
            <div class="tc-canvas-reading">${appCtx.escapeHtmlText(reading)}</div>
            <button class="tc-cfg-icon-btn" data-jump-tab="${cfgTab}" data-jump-dev="${cfgDev}" data-jump-sec="${cfgSec}" title="${cfgTitle}" aria-label="${cfgTitle}">
              <span class="fi">&#xE713;</span>
            </button>
          </div>
          ${headCapEdgeHtml}
        </div>
        <div class="tc-canvas-body">${bodyHtml}</div>
      </div>
    `;
  }

  // Win11 实时波形双栏：开启主题色时为波形 2（主题强调色），关闭主题色时自动切为波形 1（Win11 原生分类配色）
  function renderOverviewTmRail(altHost, vm, gpuAssigns, accentMode = false) {
    const telemetry = getOverviewTelemetry(vm, gpuAssigns);
    appCtx.state.tcSelected = clampTcSelection(appCtx.state.tcSelected, vm, gpuAssigns);
    const isSel = (kind, idx = 0) => appCtx.state.tcSelected.kind === kind && appCtx.state.tcSelected.idx === idx;
    const strokeOf = (fallback) => (accentMode ? 'var(--VmAccentBrush)' : fallback);
    const fillOf = (fallback) => (accentMode ? 'var(--VmChartFillBrush)' : fallback);

    const totalMemMib = Math.round((Number(vm.memoryGb) || 0) * 1024);
    const usedMemMib = vm.running
      ? (appCtx.serverAdapter.isLive && !Number.isFinite(vm.usedMemoryGb) ? null : Math.round((Number(vm.usedMemoryGb) || 0) * 1024))
      : 0;
    const memRailPair = formatMemoryPairText(usedMemMib, totalMemMib, vm.running, false);
    const memRailStat = totalMemMib <= 0
      ? '--'
      : (vm.running && usedMemMib === null ? memRailPair : `${telemetry.memPct}% ${memRailPair}`);
    const rows = [
      {
        kind: 'cpu',
        idx: 0,
        title: 'CPU',
        sub: '',
        stat: tf('{0} {1} 核心', telemetry.cpuPctText, vm.cores),
        pts: telemetry.cpuHist,
        color: '#3898EC',
        fill: 'rgba(56, 152, 236, 0.22)',
        tip: ''
      },
      {
        kind: 'mem',
        idx: 0,
        title: t('内存'),
        sub: '',
        stat: memRailStat,
        pts: telemetry.memHist,
        color: '#9D5CE6',
        fill: 'rgba(157, 92, 230, 0.22)',
        tip: ''
      }
    ];

    const indexedAccelerators = gpuAssigns.map((g, idx) => ({ g, idx, isNpu: isNpuDevice(g) }));
    const gpuItems = indexedAccelerators.filter((item) => !item.isNpu);
    const npuItems = indexedAccelerators.filter((item) => item.isNpu);
    let gpuOrdinal = 0;
    let npuOrdinal = 0;
    [...gpuItems, ...npuItems].forEach(({ g, idx, isNpu }) => {
      const live = resolveLiveGpuTelemetry(g, idx);
      const dispName = normalizeGpuTitleText(g);
      const railTitle = isNpu
        ? (npuItems.length > 1 ? `NPU ${npuOrdinal++}` : 'NPU')
        : (gpuItems.length > 1 ? `GPU ${gpuOrdinal++}` : 'GPU');
      rows.push({
        kind: 'gpu',
        idx,
        title: railTitle,
        sub: dispName,
        stat: vm.running ? (live.sampled ? `${Number(live.pct || 0).toFixed(1)}%` : '--') : '0%',
        pts: isNpu ? (live.ptsCompute || live.pts3d) : live.pts3d,
        color: '#8B5CF6',
        fill: 'rgba(139, 92, 246, 0.24)',
        tip: dispName
      });
    });

    vm.disks.forEach((d, idx) => {
      const dInfo = resolveDiskViewModel(d, idx, vm);
      const combinedDiskPts = (dInfo.readPts || []).map((v, i) => Math.min(100, Number(v || 0) + Number(dInfo.writePts?.[i] || 0)));
      rows.push({
        kind: 'disk',
        idx,
        title: vm.disks.length > 1 ? tf('磁盘 {0}', idx) : t('磁盘'),
        sub: dInfo.title,
        stat: dInfo.railStat,
        pts: combinedDiskPts.length >= 2 ? combinedDiskPts : dInfo.readPts,
        color: '#4BA63A',
        fill: 'rgba(75, 166, 58, 0.22)',
        tip: d?.path ? String(d.path) : ''
      });
    });

    vm.adapters.forEach((n, idx) => {
      const nInfo = resolveNetViewModel(n, vm);
      const combinedNetPts = (nInfo.recvPts || []).map((v, i) =>
        nInfo.scale ? Number(v || 0) + Number(nInfo.sendPts?.[i] || 0) : Math.min(100, Number(v || 0) + Number(nInfo.sendPts?.[i] || 0))
      );
      rows.push({
        kind: 'net',
        idx,
        title: vm.adapters.length > 1 ? tf('网卡 {0}', idx) : t('网卡'),
        sub: nInfo.railSub,
        stat: nInfo.railStat,
        pts: combinedNetPts.length >= 2 ? combinedNetPts : nInfo.recvPts,
        scale: nInfo.scale,
        color: '#D946EF',
        fill: 'rgba(217, 70, 239, 0.22)',
        tip: nInfo.railSub
      });
    });

    const railHtml = rows
      .map(
        (r) => `
        <button class="tmw-item ${accentMode ? 'accent-mode' : ''} ${isSel(r.kind, r.idx) ? 'selected' : ''}" data-tc-select="${r.kind}:${r.idx}"${r.tip ? ` title="${appCtx.escapeHtmlText(r.tip)}"` : ''}>
          <div class="tmw-thumb"${!accentMode ? ` style="border-color:color-mix(in srgb, var(--ChartBorderBrush) 80%, ${r.color} 20%);"` : ''}>${r.scale ? networkTraceSvg(r.pts, r.scale, strokeOf(r.color)) : renderSparkThumbSvg(r.pts, vm.running && (r.kind !== 'net' || resolveNetViewModel(vm.adapters[r.idx] || null, vm).isConnected), strokeOf(r.color), fillOf(r.fill))}</div>
          <div class="tmw-info">
            <div class="tmw-title-row">
              <span class="tmw-title">${appCtx.escapeHtmlText(r.title)}</span>
            </div>
            ${r.sub ? `<div class="tmw-sub tc-mid-fit">${appCtx.escapeHtmlText(r.sub)}</div>` : ''}
            <div class="tmw-stat">${appCtx.escapeHtmlText(r.stat)}</div>
          </div>
        </button>
      `
      )
      .join('');

    const scrollSelectors = ['.tc-left-rail', '.tc-right-card', '.tc-canvas-body'];
    const savedScrolls = scrollSelectors.map((sel) => {
      const el = altHost.querySelector?.(sel);
      return el ? { sel, top: el.scrollTop, left: el.scrollLeft } : null;
    });

    const screenCardHtml = appCtx.state.vmScreenPreviewMode === 'overview' ? appCtx.buildVmOverviewScreenCardHtml(vm) : '';
    altHost.innerHTML = `
      ${screenCardHtml}
      <div class="tc-shell tm-wide">
        <div class="tc-left-rail">${railHtml}</div>
        ${renderTcDetailCardHtml(appCtx.state.tcSelected, vm, gpuAssigns, telemetry, accentMode)}
      </div>
    `;

    const restoreAltScrolls = () => {
      savedScrolls.forEach((entry) => {
        if (!entry) return;
        const el = altHost.querySelector?.(entry.sel);
        if (el) {
          el.scrollTop = entry.top;
          el.scrollLeft = entry.left;
        }
      });
    };
    restoreAltScrolls();
    return restoreAltScrolls;
  }

  function bindInlinePathActions(scope) {
    if (!scope) return;
    scope.querySelectorAll('[data-copy]').forEach((btn) => {
      if (btn.dataset.copyBound) return;
      btn.dataset.copyBound = 'true';
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const val = btn.getAttribute('data-copy') || '';
        if (!val) return;
        navigator.clipboard?.writeText(val).catch(() => {});
        appCtx.showNotice(tf('已复制到剪贴板：{0}', val));
      });
    });
    scope.querySelectorAll('[data-reveal]').forEach((btn) => {
      if (btn.dataset.revealBound) return;
      btn.dataset.revealBound = 'true';
      btn.addEventListener('click', (e) => {
        e.stopPropagation();
        const val = btn.getAttribute('data-reveal') || '';
        if (!val) return;
        navigator.clipboard?.writeText(val).catch(() => {});
        if (appCtx.serverAdapter.isLive) {
          void openHostFsPicker({
            client: appCtx.serverAdapter.client,
            title: t('宿主机文件位置'),
            mode: 'file',
            initialPath: val
          });
          return;
        }
        appCtx.showNotice(tf('已在资源管理器定位：{0}', val));
      });
    });
  }

  function bindVmScreenActionButtons(scope) {
    if (!scope) return;
    scope.querySelectorAll('[data-vm-screen-action]').forEach((btn) => {
      if (btn.dataset.screenActionBound) return;
      btn.dataset.screenActionBound = '1';
      btn.addEventListener('click', () => {
        const action = btn.getAttribute('data-vm-screen-action');
        if (action === 'refresh') {
          appCtx.state.vmScreenRefreshSeq += 1;
          const curVm = appCtx.getVm();
          if (appCtx.serverAdapter.isLive && curVm?.running) {
            void appCtx.requestLiveVmScreenshot(curVm, true);
          }
          appCtx.renderDashboardSummary();
          renderOverview();
        } else if (action === 'connect') {
          document.getElementById('vmConnectBtn')?.click();
        } else if (action === 'demo-start') {
          void appCtx.applyHostCandidatePayload({ vmScreenDemoPower: 'start' });
        }
      });
    });
  }

  function bindDesktopAltEvents(altHost) {
    bindInlinePathActions(altHost);
    bindVmScreenActionButtons(altHost);
    altHost.querySelectorAll('[data-tc-select]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const [kind, idxStr] = (btn.getAttribute('data-tc-select') || 'cpu:0').split(':');
        const idx = Number(idxStr) || 0;
        appCtx.state.tcSelected = { kind, idx };
        if (kind === 'gpu') appCtx.state.selectedGpuIdx = idx;
        if (kind === 'disk') appCtx.state.selectedDiskIdx = idx;
        if (kind === 'net') appCtx.state.selectedNetIdx = idx;
        renderOverview();
      });
    });
    altHost.querySelectorAll('[data-jump-tab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const tab = btn.getAttribute('data-jump-tab');
        const dev = btn.getAttribute('data-jump-dev');
        const sec = btn.getAttribute('data-jump-sec');
        if (!tab) return;
        appCtx.state.activeTabKey = tab;
        if (tab === 'processor' && sec !== null && sec !== '') {
          appCtx.state.processorSectionIdx = Number(sec) || 0;
        } else if (tab === 'memory' && sec !== null && sec !== '') {
          appCtx.state.memorySectionIdx = Number(sec) || 0;
        } else if (tab === 'devices' && dev) {
          appCtx.state.deviceSubKey = dev;
        }
        appCtx.renderPageTabs();
        appCtx.renderActiveWorkspace();
      });
    });
  }

  function renderOverview() {
    const { vm, gpuAssigns } = getEffectiveOverviewTarget();
    const origEl = document.getElementById('vmOverviewOriginal');
    const altHost = document.getElementById('vmOverviewAltHost');
    const origScreenHost = document.getElementById('vmOverviewScreenOriginalHost');
    const overviewScrollEl = document.getElementById('vmOverviewScroll');
    const savedOuterScroll = overviewScrollEl
      ? { top: overviewScrollEl.scrollTop, left: overviewScrollEl.scrollLeft }
      : null;

    if (origScreenHost) {
      const showOrigScreen = appCtx.state.overviewLayout === 'original' && appCtx.state.vmScreenPreviewMode === 'overview';
      origScreenHost.hidden = !showOrigScreen;
      origScreenHost.innerHTML = showOrigScreen ? appCtx.buildVmOverviewScreenCardHtml(vm) : '';
      if (showOrigScreen) bindVmScreenActionButtons(origScreenHost);
    }

    if (origEl && altHost) {
      const isOrig = appCtx.state.overviewLayout === 'original';
      origEl.hidden = !isOrig;
      altHost.hidden = isOrig;
      altHost.classList.toggle('mode-fill', !isOrig);
      altHost.classList.toggle('has-overview-screen', !isOrig && appCtx.state.vmScreenPreviewMode === 'overview');
      if (!isOrig) {
        const restoreAltScrolls = renderOverviewTmRail(altHost, vm, gpuAssigns, appCtx.state.useThemeAccentForHeader);
        bindDesktopAltEvents(altHost);
        appCtx.layoutDynamicGrids();
        restoreAltScrolls();
        if (overviewScrollEl && savedOuterScroll) {
          overviewScrollEl.scrollTop = savedOuterScroll.top;
          overviewScrollEl.scrollLeft = savedOuterScroll.left;
        }
        requestAnimationFrame(appCtx.layoutDynamicGrids);
        return;
      }
    }

    const cpuCard = document.getElementById('metricCpuCard');
    const memCard = document.getElementById('metricMemCard');
    const cpuVal = document.getElementById('cpuReadingVal');
    const memVal = document.getElementById('memReadingVal');
    const resourceDetailsBox = document.getElementById('resourceDetailsBox');
    const coreCharts = document.getElementById('overviewCoreCharts');
    const memBox = document.getElementById('overviewMemoryBox');
    const savedResourceScroll = resourceDetailsBox
      ? { top: resourceDetailsBox.scrollTop, left: resourceDetailsBox.scrollLeft }
      : null;
    const savedCoreScroll = coreCharts
      ? { top: coreCharts.scrollTop, left: coreCharts.scrollLeft }
      : null;

    if (cpuCard && memCard) {
      cpuCard.classList.toggle('selected', appCtx.state.selectedResource === 'cpu');
      memCard.classList.toggle('selected', appCtx.state.selectedResource === 'mem');
    }

    const origTelemetry = getOverviewTelemetry(vm, gpuAssigns);

    if (cpuVal) {
      cpuVal.innerHTML = vm.running
        ? `${origTelemetry.cpuPctNum.toFixed(1)}<span class="unit"> %</span>`
        : `0.0<span class="unit"> %</span>`;
    }
    if (memVal) {
      memVal.innerHTML = vm.running
        ? `${vm.usedMemoryGb.toFixed(1)} / ${vm.memoryGb.toFixed(1)}<span class="unit"> GB</span>`
        : `0.0 / 0.0<span class="unit"> GB</span>`;
    }

    if (coreCharts && memBox) {
      const showCpu = appCtx.state.selectedResource === 'cpu';
      coreCharts.hidden = !showCpu;
      memBox.hidden = showCpu;

      if (showCpu) {
        const cards = [];
        for (let i = 0; i < vm.cores; i++) {
          const { base, pts } = getCoreSample(i);
          cards.push(createUsageChartHtml(`${i}`, vm.running, `${base}%`, pts, false, 104));
        }
        coreCharts.innerHTML = cards.join('');
      } else {
        // VmDashboardView.xaml.cs line 16: new("内存使用趋势", VmUsageChartKind.Memory)
        const memChartHost = document.getElementById('overviewMemoryChartHost');
        const pct = origTelemetry.memPct;
        if (memChartHost) {
          memChartHost.innerHTML = createUsageChartHtml(
            t('内存使用趋势'),
            vm.running,
            `${pct}%`,
            origTelemetry.memHist,
            false,
            214
          );
        }
      }
    }
    appCtx.layoutDynamicGrids();

    // DeviceTabs (VmDashboardView.Settings.cs lines 26-27: SetGlyphs("\uF211", "\uEDA2", "\uE774"))
    const devTabsBar = document.getElementById('deviceTabsBar');
    if (devTabsBar) {
      const devTabs = [
        { glyph: '&#xF211;', label: tf('显卡 {0}', gpuAssigns.length) },
        { glyph: '&#xEDA2;', label: tf('存储 {0}', vm.disks.length) },
        { glyph: '&#xE839;', label: tf('网卡 {0}', vm.adapters.length) }
      ];
      devTabsBar.innerHTML = devTabs
        .map(
          (dt, idx) => `
          <button class="vm-tab-btn ${appCtx.state.selectedDeviceTab === idx ? 'selected' : ''}" data-dev-tab="${idx}">
            <span class="fi" style="font-size:16px;">${dt.glyph}</span>
            <span>${dt.label}</span>
          </button>
        `
        )
        .join('');
      devTabsBar.querySelectorAll('[data-dev-tab]').forEach((btn) => {
        btn.addEventListener('click', () => {
          appCtx.state.selectedDeviceTab = Number(btn.getAttribute('data-dev-tab'));
          renderOverview();
        });
      });
    }

    const gpuPanel = document.getElementById('devPanelGpu');
    const storagePanel = document.getElementById('devPanelStorage');
    const netPanel = document.getElementById('devPanelNetwork');
    if (gpuPanel && storagePanel && netPanel) {
      gpuPanel.hidden = appCtx.state.selectedDeviceTab !== 0;
      storagePanel.hidden = appCtx.state.selectedDeviceTab !== 1;
      netPanel.hidden = appCtx.state.selectedDeviceTab !== 2;

      // Panel 0: GPU (VmDashboardView.Presentation.cs lines 12, 85-93)
      if (gpuAssigns.length === 0) {
        gpuPanel.innerHTML = `<div style="opacity:0.6;font-size:13px;margin:0 4px;">${t('未分配 GPU')}</div>`;
      } else {
        const selectors = gpuAssigns
          .map(
            (g, idx) => `
            <button class="vm-metric-card ${idx === 0 ? 'selected' : ''}">
              <span class="fi vm-metric-icon">&#xF211;</span>
              <div class="vm-metric-text-stack">
                <div class="vm-metric-title">${appCtx.escapeHtmlText(g.name)}</div>
              </div>
              <div class="vm-metric-reading"></div>
            </button>
          `
          )
          .join('');
        const liveGpu = resolveLiveGpuTelemetry(gpuAssigns[0], 0);
        const bodyHtml = !vm.running
          ? `<div style="opacity:0.6;font-size:13px;margin:0 4px;">${t('虚拟机未启动')}</div>`
          : `
            <div class="gpu-charts-grid">
              ${createUsageChartHtml(t('3D 渲染'), true, `${liveGpu.pct}%`, liveGpu.pts3d, true, 148)}
              ${createUsageChartHtml(t('数据复制'), true, `${liveGpu.ptsCopy.at(-1) ?? 0}%`, liveGpu.ptsCopy, true, 148)}
              ${createUsageChartHtml(t('视频编码'), true, `${liveGpu.ptsEnc.at(-1) ?? 0}%`, liveGpu.ptsEnc, true, 148)}
              ${createUsageChartHtml(t('视频解码'), true, `${liveGpu.ptsDec.at(-1) ?? 0}%`, liveGpu.ptsDec, true, 148)}
            </div>
          `;
        gpuPanel.innerHTML = `
          <div class="metric-selectors-grid">${selectors}</div>
          ${bodyHtml}
        `;
      }

      // Panel 1: Storage (VmDashboardView.Devices.cs lines 90-133, 149-175)
      const diskCards = vm.disks
        .map((d, idx) => {
          const sel = idx === appCtx.state.selectedDiskIdx;
          return `
            <button class="vm-metric-card ${sel ? 'selected' : ''}" data-disk-idx="${idx}">
              <span class="fi vm-metric-icon">${appCtx.escapeHtmlText(d.glyph)}</span>
              <div class="vm-metric-text-stack">
                <div class="vm-metric-title">${appCtx.escapeHtmlText(d.title)}</div>
                <div class="vm-metric-subline">
                  <span class="vm-metric-subtitle">${appCtx.escapeHtmlText(d.subtitle)}</span>
                  <span class="vm-metric-secreading">${appCtx.escapeHtmlText(d.fileSizeText)} / ${appCtx.escapeHtmlText(d.capacityText)}</span>
                </div>
              </div>
              <div class="vm-metric-reading"></div>
            </button>
          `;
        })
        .join('');
      const activeDisk = vm.disks[appCtx.state.selectedDiskIdx] || vm.disks[0];
      if (!activeDisk) {
        storagePanel.innerHTML = `<div style="opacity:0.6;font-size:13px;margin:0 4px;">${t('暂无存储设备')}</div>`;
      } else {
        const dView = resolveDiskViewModel(activeDisk, appCtx.state.selectedDiskIdx, vm);
        const [fileNum = dView.fileSizeText, fileUnit = ''] = String(dView.fileSizeText || '--').split(' ');
        const [capNum = dView.capacityText, capUnit = ''] = String(dView.capacityText || '--').split(' ');
        storagePanel.innerHTML = `
          <div class="metric-selectors-grid">${diskCards}</div>
          <div style="display:flex;flex-direction:column;gap:12px;">
            <div>
              <div class="storage-capacity-line">
                <div><span class="cap-label">${t('文件占用')}</span><span class="cap-num">${appCtx.escapeHtmlText(fileNum)}</span> <span>${appCtx.escapeHtmlText(fileUnit)}</span></div>
                <div><span class="cap-label">${t('虚拟容量')}</span><span class="cap-num">${appCtx.escapeHtmlText(capNum)}</span> <span>${appCtx.escapeHtmlText(capUnit)}</span></div>
              </div>
              <div class="storage-capacity-meter">
                <div class="storage-capacity-fill" style="width:${((dView.ratio || 0) * 100).toFixed(1)}%;"></div>
              </div>
            </div>
            <div class="transfer-charts-grid">
              ${createUsageChartHtml(t('读取'), vm.running, dView.readRate, dView.readPts, false, 132)}
              ${createUsageChartHtml(t('写入'), vm.running && !dView.isIso, dView.writeRate, dView.writePts, false, 132)}
            </div>
          </div>
        `;
      }
      storagePanel.querySelectorAll('[data-disk-idx]').forEach((btn) => {
        btn.addEventListener('click', () => {
          appCtx.state.selectedDiskIdx = Number(btn.getAttribute('data-disk-idx'));
          renderOverview();
        });
      });

      // Panel 2: Network (VmDashboardView.Devices.cs lines 135-146, 207-277)
      const netCards = vm.adapters
        .map((n, idx) => {
          const sel = idx === appCtx.state.selectedNetIdx;
          const nv = resolveNetViewModel(n, vm);
          const secReading = nv.railStat;
          return `
            <button class="vm-metric-card ${sel ? 'selected' : ''}" data-net-idx="${idx}">
              <span class="fi vm-metric-icon">&#xE839;</span>
              <div class="vm-metric-text-stack">
                <div class="vm-metric-title">${appCtx.escapeHtmlText(n.title)}</div>
                <div class="vm-metric-subline">
                  <span class="vm-metric-subtitle">${appCtx.escapeHtmlText(n.subtitle)}</span>
                  <span class="vm-metric-secreading">${appCtx.escapeHtmlText(secReading)}</span>
                </div>
              </div>
              <div class="vm-metric-reading"></div>
            </button>
          `;
        })
        .join('');
      const activeNet = vm.adapters[appCtx.state.selectedNetIdx] || vm.adapters[0];
      if (!activeNet) {
        netPanel.innerHTML = `<div style="opacity:0.6;font-size:13px;margin:0 4px;">${t('暂无网络适配器')}</div>`;
      } else {
        const netInfo = resolveNetViewModel(activeNet, vm);
        const firstIpv4 = netInfo.ipv4List[0] || '';
        const firstIpv6 = netInfo.ipv6List[0] || '';
        const safeIpv4 = appCtx.escapeHtmlText(firstIpv4);
        const safeIpv6 = appCtx.escapeHtmlText(firstIpv6);
        const safeMac = appCtx.escapeHtmlText(netInfo.macAddress);
        const ipv4Html =
          vm.running && safeIpv4
            ? `<button class="network-copy-btn" data-copy="${safeIpv4}"><span>${safeIpv4}</span><span class="fi" style="font-size:12px;opacity:0.5;">&#xE8C8;</span></button>`
            : `<span style="font-size:12px;opacity:0.8;">--</span>`;
        const ipv6Html =
          vm.running && safeIpv6
            ? `<button class="network-copy-btn" data-copy="${safeIpv6}"><span>${safeIpv6}</span><span class="fi" style="font-size:12px;opacity:0.5;">&#xE8C8;</span></button>`
            : `<span style="font-size:12px;opacity:0.8;">--</span>`;

        netPanel.innerHTML = `
          <div class="metric-selectors-grid">${netCards}</div>
          <div class="network-addresses-stack">
            <div class="network-addresses-pair">
              <div class="network-addr-group">
                <span class="network-addr-title">MAC</span>
                <button class="network-copy-btn" data-copy="${safeMac}">
                  <span>${safeMac}</span>
                  <span class="fi" style="font-size:12px;opacity:0.5;">&#xE8C8;</span>
                </button>
              </div>
              <div class="network-addr-group">
                <span class="network-addr-title">IPv4</span>
                ${ipv4Html}
              </div>
            </div>
            <div class="network-addr-group">
              <span class="network-addr-title">IPv6</span>
              ${ipv6Html}
            </div>
          </div>
          <div class="transfer-charts-grid">
            ${createUsageChartHtml(t('发送'), netInfo.activeChart, netInfo.sendRate, netInfo.sendPts, false, 132, netInfo.scale)}
            ${createUsageChartHtml(t('接收'), netInfo.activeChart, netInfo.recvRate, netInfo.recvPts, false, 132, netInfo.scale)}
          </div>
        `;
      }
      netPanel.querySelectorAll('[data-copy]').forEach((btn) => {
        btn.addEventListener('click', () => {
          const val = btn.getAttribute('data-copy');
          navigator.clipboard?.writeText(val).catch(() => {});
          appCtx.showNotice(tf('已复制到剪贴板：{0}', val));
        });
      });
    }
    if (resourceDetailsBox && savedResourceScroll) {
      resourceDetailsBox.scrollTop = savedResourceScroll.top;
      resourceDetailsBox.scrollLeft = savedResourceScroll.left;
    }
    if (coreCharts && savedCoreScroll) {
      coreCharts.scrollTop = savedCoreScroll.top;
      coreCharts.scrollLeft = savedCoreScroll.left;
    }
    if (overviewScrollEl && savedOuterScroll) {
      overviewScrollEl.scrollTop = savedOuterScroll.top;
      overviewScrollEl.scrollLeft = savedOuterScroll.left;
    }
    requestAnimationFrame(appCtx.layoutDynamicGrids);
  }

  Object.assign(appCtx, {
    bindInlinePathActions,
    ensureDemoMemoryRangeActive,
    getEffectiveOverviewTarget,
    getMemoryField,
    getProcessorField,
    renderOverview,
    renderTitleFirstKvItemHtml
  });
}
