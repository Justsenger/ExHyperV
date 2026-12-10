import { createVmOverviewDeviceCards } from './vm-overview-devices.js';
import { createVmOverviewNetworkCard } from './vm-overview-network.js';
import { openHostFsPicker } from '../host-fs-picker.js';
import { t, tf, tk } from '../i18n.js';
import { networkTraceSvg } from '../network-chart.js';
import { MEMORY_SECTIONS, PROCESSOR_SECTIONS, renderNpuIconSvg } from '../ui-design-data.js';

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
    /** @type {{title: string, valueHtml: string, tooltip: string, wide?: boolean, caution?: boolean}[]} */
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

  const { renderTitleFirstKvItemHtml, isNpuDevice, resolveLiveGpuTelemetry, normalizeGpuTitleText, buildGpuCanvasHtml, resolveDiskViewModel, buildDiskCanvasHtml, getDiskCapacityMeta, DISK_CAP_EDGE_CLASS } = createVmOverviewDeviceCards({
    appCtx,
    resolveOverviewChartColors,
    createUsageChartHtml
  });

  const { resolveNetViewModel, buildNetCanvasHtml } = createVmOverviewNetworkCard({
    appCtx,
    renderTitleFirstKvItemHtml,
    resolveOverviewChartColors,
    createUsageChartHtml
  });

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
    /** @type {{kind: string, idx: number, title: string, sub: string, stat: string, pts: number[], color: string, fill: string, tip: string, scale?: number}[]} */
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
