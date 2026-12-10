import { t, tf, tk } from '../i18n.js';

export function createVmOverviewDeviceCards({
  appCtx,
  resolveOverviewChartColors,
  createUsageChartHtml
}) {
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

    // Keep the file location on its own bottom row.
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

  return { renderTitleFirstKvItemHtml, isNpuDevice, resolveLiveGpuTelemetry, normalizeGpuTitleText, buildGpuCanvasHtml, resolveDiskViewModel, buildDiskCanvasHtml, getDiskCapacityMeta, DISK_CAP_EDGE_CLASS };
}
