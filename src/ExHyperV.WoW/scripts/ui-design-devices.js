/* Unified Device Workbench & GPU-PV Layout Candidates (Restrained WinUI 3)
 * Only GPU-PV (No DDA, No Performance Charts).
 */
import {
  parseStorageSizeGb,
  normalizeStorageVhdMeta,
  storageItemsToVmDisks,
  formatVmSummaryConfigText,
  formatNicMacColon,
  createNicAdapterState,
  networkItemsToVmAdapters,
  renderNpuIconSvg
} from './ui-design-data.js';

export function escapeDeviceHtml(text = '') {
  return String(text ?? '')
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&#39;');
}

function withFreshVmContext(ctx, fallbackVm) {
  const liveVm = typeof ctx?.getVm === 'function' ? ctx.getVm() : null;
  if (!liveVm || liveVm === ctx?.vm) return ctx;
  return { ...ctx, vm: liveVm || fallbackVm };
}

function renderPivotTrackHtml(tabsInnerHtml, trailingActionsHtml = '', opts = {}) {
  opts.setPageTabsTrailingAction?.('', null);
  const actions = String(trailingActionsHtml || '').trim();
  if (!actions) {
    return `<div class="st-pivot-track" role="tablist">${tabsInnerHtml}</div>`;
  }
  return `
    <div class="st-pivot-track has-actions">
      <div class="st-pivot-tabs" role="tablist">${tabsInnerHtml}</div>
      <div class="st-pivot-actions">${actions}</div>
    </div>
  `;
}

/** Sorts picker candidates with usable items first, preserving original order within each tier. */
function sortPickerByAvailability(items = [], getTier) {
  return [...items]
    .map((item, idx) => ({ item, idx, tier: getTier(item, idx) }))
    .sort((a, b) => a.tier - b.tier || a.idx - b.idx)
    .map((entry) => entry.item);
}

function resolveManu(g) {
  if (g.manu) return g.manu;
  const n = (g.name || '').toUpperCase();
  if (n.includes('NVIDIA') || n.includes('GEFORCE') || n.includes('RTX') || n.includes('GTX') || n.includes('QUADRO') || n.includes('TESLA')) return 'NVIDIA';
  if (n.includes('AMD') || n.includes('RADEON')) return 'AMD';
  if (n.includes('INTEL') || n.includes('ARC') || n.includes('IRIS') || n.includes('UHD')) return 'Intel';
  if (n.includes('QUALCOMM') || n.includes('ADRENO') || n.includes('HEXAGON') || n.includes('SNAPDRAGON')) return 'Qualcomm Incorporated';
  if (n.includes('LISUAN') || n.includes('砺算')) return 'Lisuan';
  if (n.includes('MOORE') || n.includes('MTT') || n.includes('摩尔线程')) return 'Moore Threads';
  if (n.includes('GLENFLY') || n.includes('ARISE') || n.includes('格兰菲')) return 'Glenfly';
  if (n.includes('ZHAOXIN') || n.includes('兆芯')) return 'Zhaoxin';
  if (n.includes('INNOSILICON') || n.includes('FANTASY') || n.includes('芯动')) return 'Innosilicon';
  if (n.includes('MATROX')) return 'Matrox';
  return '';
}

function resolveVendor(g) {
  return g.vendor || resolveManu(g);
}

function resolveGpuVendorKey(g) {
  const manu = (resolveManu(g) || '').toUpperCase();
  const name = (g.name || '').toLowerCase();
  if (manu.includes('NVIDIA') || name.includes('nvidia') || name.includes('geforce') || name.includes('rtx') || name.includes('gtx') || name.includes('quadro') || name.includes('tesla')) {
    return 'nvidia';
  }
  if (manu.includes('AMD') || manu.includes('ADVANCED') || name.includes('radeon') || name.includes('amd')) {
    return 'amd';
  }
  if (manu.includes('QUALCOMM') || name.includes('qualcomm') || name.includes('adreno') || name.includes('hexagon') || name.includes('snapdragon')) {
    return 'qualcomm';
  }
  if (manu.includes('INTEL') || name.includes('intel')) {
    return 'intel';
  }
  if (manu.includes('LISUAN') || manu.includes('砺算') || name.includes('lisuan') || name.includes('砺算')) {
    return 'lisuan';
  }
  if (manu.includes('MOORE') || manu.includes('摩尔') || name.includes('moore') || name.includes('mtt ') || name.includes('摩尔')) {
    return 'moore-threads';
  }
  if (manu.includes('GLENFLY') || manu.includes('格兰菲') || name.includes('glenfly') || name.includes('arise') || name.includes('格兰菲')) {
    return 'glenfly';
  }
  if (manu.includes('ZHAOXIN') || manu.includes('兆芯') || name.includes('zhaoxin') || name.includes('兆芯')) {
    return 'zhaoxin';
  }
  if (manu.includes('INNOSILICON') || manu.includes('芯动') || name.includes('innosilicon') || name.includes('fantasy') || name.includes('芯动')) {
    return 'innosilicon';
  }
  if (manu.includes('MATROX') || name.includes('matrox')) {
    return 'matrox';
  }
  return 'generic';
}

function resolveGpuVectorPath(g) {
  return `/ui-design/gpu/${resolveGpuVendorKey(g)}.svg`;
}

function renderGpuIconBadgeHtml(g, iconStyle = 'vector', size = 38) {
  if (iconStyle === 'vector') {
    const vendorKey = resolveGpuVendorKey(g);
    const vectorPath = `/ui-design/gpu/${vendorKey}.svg`;
    return `<div class="dev-gpu-vector-box dev-gpu-vector-box--${vendorKey}" style="width:${size}px;height:${size}px;"><img src="${vectorPath}" alt="" draggable="false" /></div>`;
  }
  const fontSize = Math.max(14, Math.round(size * 0.45));
  const isNpu = String(g?.deviceKind || '').toLowerCase() === 'npu';
  const inner = isNpu ? renderNpuIconSvg(fontSize) : `<span class="fi">&#xF211;</span>`;
  return `<div class="tc-head-icon-box" style="width:${size}px;height:${size}px;font-size:${fontSize}px;">${inner}</div>`;
}

function renderUpdateIconSvg(iconKey = 'upgrade-base', size = 15) {
  return `<span class="fi" style="font-size:${size}px;" aria-hidden="true">&#xE898;</span>`;
}

function resolveDeviceMemoryDisplay(g) {
  const isNpu = String(g?.deviceKind || '').toLowerCase() === 'npu';
  const rawDedicated = String(g?.memoryText || '').replace(/,/g, '').trim();
  const rawShared = String(g?.sharedMemoryText || '').replace(/,/g, '').trim();
  if (isNpu) {
    const val = rawShared || (rawDedicated && rawDedicated !== '--' ? rawDedicated : '--');
    return { title: '共享内存', value: val, copy: val !== '--' ? val : '' };
  }
  const m = rawDedicated.match(/^([\d.]+)\s*(TB|GB|MB|MiB|GiB)$/i);
  let dedicatedGb = 0;
  if (m) {
    const n = parseFloat(m[1]) || 0;
    const u = m[2].toUpperCase();
    dedicatedGb = u === 'TB' ? n * 1024 : u.startsWith('M') ? n / 1024 : n;
  }
  const val = dedicatedGb > 0 && dedicatedGb < 0.5 && rawShared
    ? rawShared
    : (rawDedicated && rawDedicated !== '--' ? rawDedicated : (rawShared || '--'));
  return { title: '显存', value: val, copy: val !== '--' ? val : '' };
}

function normalizeWowGpuKey(raw) {
  let s = String(raw || '').trim().toUpperCase();
  if (s.startsWith('\\\\?\\')) s = s.slice(4);
  const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
  if (brace >= 0) s = s.slice(0, brace);
  return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
}

function normalizeWowLocalPath(raw) {
  return String(raw || '').trim().replace(/\//g, '\\').toLowerCase();
}

function resolveGpuDriverDisplay(g, hostGpus, demoDriverMismatch, isLiveMode = false) {
  const targetKey = normalizeWowGpuKey(g.instanceId);
  const matchedHost = targetKey
    ? hostGpus.find((h) => h.instanceId && normalizeWowGpuKey(h.instanceId) === targetKey)
    : null;
  const rawGuest = typeof g.guestDriverVersion === 'string'
    ? g.guestDriverVersion.trim()
    : (typeof g.driverVersion === 'string' ? g.driverVersion.trim() : '');
  const hasRecordedGuest = Boolean(rawGuest && rawGuest !== '--' && rawGuest !== '未部署');
  const guestDriver = hasRecordedGuest ? rawGuest : '未部署';
  const matchedHostVer = typeof matchedHost?.driverVersion === 'string' && matchedHost.driverVersion.trim()
    ? matchedHost.driverVersion.trim()
    : (typeof g.hostDriverVersion === 'string' ? g.hostDriverVersion.trim() : '');
  const adapterMismatch = Boolean(g.hasDriverUpdate || (!isLiveMode && demoDriverMismatch));
  const hostDriver = isLiveMode
    ? (matchedHostVer || (hasRecordedGuest ? rawGuest : ''))
    : !hasRecordedGuest
      ? matchedHostVer || (adapterMismatch ? '31.0.180.0' : '')
      : adapterMismatch && (!matchedHostVer || matchedHostVer === rawGuest)
        ? '31.0.180.0'
        : matchedHostVer || rawGuest;
  const hasDriverUpdate = Boolean(
    isLiveMode
      ? (g.hasDriverUpdate || (matchedHostVer && (!hasRecordedGuest || matchedHostVer !== rawGuest)))
      : (adapterMismatch || (hostDriver && (!hasRecordedGuest || hostDriver !== rawGuest)))
  );
  const driverText = hasDriverUpdate && hostDriver ? `${guestDriver}（宿主机 ${hostDriver}）` : guestDriver;
  return {
    guestDriver,
    hostDriver,
    hasDriverUpdate,
    driverText,
    copyValue: hasRecordedGuest ? rawGuest : ''
  };
}

function markVmGpuDriversDeployed(assigns, hostGpus) {
  (assigns || []).forEach((item) => {
    const matchedHost = hostGpus.find(
      (h) => h.instanceId && item.instanceId && h.instanceId.toLowerCase() === item.instanceId.toLowerCase()
    );
    item.driverVersion = matchedHost?.driverVersion || item.driverVersion || '31.0.170.0';
  });
}

function renderAddGpuButtonHtml(btnStyle = 'accent-icon-text', opts = {}) {
  const { compact = false, fab = false, isNpu = false } = opts;
  const label = isNpu ? '添加 NPU' : '添加 GPU';
  const compactCls = compact ? 'is-compact' : '';
  const fabPillCls = fab ? 'is-fab-pill' : '';
  const roundSizeCls = fab ? 'is-fab' : compact ? 'is-sm' : '';
  const plusSize = fab ? 18 : compact ? 13 : 15;
  const textPlusSize = compact ? 11.5 : 13;

  if (btnStyle === 'accent-text') {
    return `<button class="winui-btn accent ${compactCls} ${fabPillCls}" id="gpuOpenSelectBtn" type="button">${label}</button>`;
  }
  if (btnStyle === 'accent-circle') {
    return `<button class="round-icon-btn accent ${roundSizeCls}" id="gpuOpenSelectBtn" type="button" title="${label}" aria-label="${label}"><span class="fi" style="font-size:${plusSize}px;">&#xE710;</span></button>`;
  }
  if (btnStyle === 'round-icon') {
    return `<button class="round-icon-btn ${roundSizeCls}" id="gpuOpenSelectBtn" type="button" title="${label}" aria-label="${label}"><span class="fi" style="font-size:${plusSize}px;">&#xE710;</span></button>`;
  }
  if (btnStyle === 'secondary-icon-text') {
    return `<button class="winui-btn dev-add-btn ${compactCls} ${fabPillCls}" id="gpuOpenSelectBtn" type="button"><span class="fi" style="font-size:${textPlusSize}px;">&#xE710;</span><span>${label}</span></button>`;
  }
  return `<button class="winui-btn accent dev-add-btn ${compactCls} ${fabPillCls}" id="gpuOpenSelectBtn" type="button"><span class="fi" style="font-size:${textPlusSize}px;">&#xE710;</span><span>${label}</span></button>`;
}

function renderAddGpuRowCardHtml(btnStyle = 'secondary-icon-text', isEmpty = false, isNpu = false) {
  const isAccent = btnStyle === 'accent-icon-text' || btnStyle === 'accent-text' || btnStyle === 'accent-circle';
  const isCircle = btnStyle === 'accent-circle' || btnStyle === 'round-icon';
  const badgeClass = `dev-add-card-badge ${isCircle ? 'is-circle' : ''} ${isAccent ? 'is-accent' : ''}`.trim();
  const label = isNpu ? '添加 NPU' : '添加 GPU';

  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="gpuOpenSelectBtn" type="button">
      <div class="dev-add-card-left">
        <div class="${badgeClass}"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">${label}</div>
        </div>
      </div>
    </button>
  `;
}

function getVmExpectedLinuxArch(vm) {
  const hint = `${vm?.id || ''} ${vm?.name || ''}`;
  return /arm64|aarch64/i.test(hint) ? 'aarch64' : 'x86_64';
}

async function decompressDeflateRaw(slice) {
  if (typeof DecompressionStream === 'undefined') {
    throw new Error('当前浏览器不支持解析压缩包内容');
  }
  const stream = new Blob([slice]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
  const buf = await new Response(stream).arrayBuffer();
  return new Uint8Array(buf);
}

async function parseZipEntries(buffer) {
  const len = buffer.byteLength;
  if (len < 22) throw new Error('文件大小异常，不是有效的 ZIP 压缩包');
  const view = new DataView(buffer);
  const minOffset = Math.max(0, len - 65557);
  let eocdPos = -1;
  for (let i = len - 22; i >= minOffset; i -= 1) {
    if (view.getUint32(i, true) === 0x06054b50) {
      eocdPos = i;
      break;
    }
  }
  if (eocdPos < 0) throw new Error('文件损坏或不是有效的 ZIP 压缩包');
  const totalEntries = view.getUint16(eocdPos + 10, true);
  const cdSize = view.getUint32(eocdPos + 12, true);
  const cdOffset = view.getUint32(eocdPos + 16, true);
  if (cdOffset + cdSize > len) throw new Error('ZIP 目录索引超出文件范围');

  const entries = new Map();
  const decoder = new TextDecoder('utf-8');
  let cursor = cdOffset;
  for (let i = 0; i < totalEntries && cursor + 46 <= cdOffset + cdSize; i += 1) {
    if (view.getUint32(cursor, true) !== 0x02014b50) {
      throw new Error('ZIP 中央目录记录损坏');
    }
    const method = view.getUint16(cursor + 10, true);
    const compSize = view.getUint32(cursor + 20, true);
    const uncompSize = view.getUint32(cursor + 24, true);
    const nameLen = view.getUint16(cursor + 28, true);
    const extraLen = view.getUint16(cursor + 30, true);
    const commentLen = view.getUint16(cursor + 32, true);
    const localHeaderOffset = view.getUint32(cursor + 42, true);
    if (compSize === 0xffffffff || uncompSize === 0xffffffff) {
      throw new Error('不支持超限 ZIP64 分卷条目');
    }
    const rawName = decoder.decode(new Uint8Array(buffer, cursor + 46, nameLen));
    const name = rawName.replace(/\\/g, '/').replace(/^\.\//, '');
    entries.set(name, {
      name,
      method,
      compSize,
      uncompSize,
      localHeaderOffset,
      async readBytes() {
        if (localHeaderOffset + 30 > len || view.getUint32(localHeaderOffset, true) !== 0x04034b50) {
          throw new Error(`条目头损坏：${name}`);
        }
        const lfNameLen = view.getUint16(localHeaderOffset + 26, true);
        const lfExtraLen = view.getUint16(localHeaderOffset + 28, true);
        const dataStart = localHeaderOffset + 30 + lfNameLen + lfExtraLen;
        if (dataStart + compSize > len) {
          throw new Error(`条目数据截断：${name}`);
        }
        const rawSlice = new Uint8Array(buffer, dataStart, compSize);
        if (method === 0) return rawSlice;
        if (method === 8) return decompressDeflateRaw(rawSlice);
        throw new Error(`不支持的压缩算法 (${method})：${name}`);
      }
    });
    cursor += 46 + nameLen + extraLen + commentLen;
  }
  if (entries.size === 0) throw new Error('压缩包内没有任何文件');
  return entries;
}

async function computeSha256Hex(bytes) {
  if (typeof crypto === 'undefined' || !crypto.subtle?.digest) return null;
  const hashBuf = await crypto.subtle.digest('SHA-256', bytes);
  return Array.from(new Uint8Array(hashBuf))
    .map((b) => b.toString(16).padStart(2, '0'))
    .join('');
}

function assertElfArch(bytes, expectedArch, allowedTypes, label) {
  if (bytes.length < 64 || bytes[0] !== 0x7f || bytes[1] !== 0x45 || bytes[2] !== 0x4c || bytes[3] !== 0x46 || bytes[4] !== 2 || bytes[5] !== 1) {
    throw new Error(`二进制格式异常：${label}`);
  }
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const eType = view.getUint16(16, true);
  const eMachine = view.getUint16(18, true);
  const expectedMachine = expectedArch === 'aarch64' ? 183 : 62;
  if (!allowedTypes.includes(eType) || eMachine !== expectedMachine) {
    throw new Error(`ELF 架构不匹配：${label}`);
  }
}

async function inspectLocalLinuxPvBundle(file, expectedArch) {
  try {
    const buffer = await file.arrayBuffer();
    const entries = await parseZipEntries(buffer);
    const required = [
      'manifest.json',
      'prebuilt/index.json',
      'LICENSE',
      'guest/setup',
      'guest/gpupv-guest',
      'guest/d3d12-compute',
      'lib/libdxcore.so',
      'lib/libd3d12.so',
      'lib/libd3d12core.so'
    ];
    const missing = required.filter((req) => !entries.has(req));
    const hasKernelTree = Array.from(entries.keys()).some((k) => k.startsWith('kernel/') && !k.endsWith('/'));
    if (!hasKernelTree) missing.push('kernel/');
    if (missing.length > 0) {
      return { ok: false, error: `非有效的 linuxpv 部署包，缺少：${missing.slice(0, 3).join('、')}` };
    }

    const decoder = new TextDecoder('utf-8');
    let meta;
    try {
      meta = JSON.parse(decoder.decode(await entries.get('manifest.json').readBytes()));
    } catch {
      return { ok: false, error: 'manifest.json 解析失败，文件可能已损坏' };
    }
    if (meta?.schemaVersion !== 1 && meta?.schemaVersion !== 2) {
      return { ok: false, error: `不支持的部署包格式版本 (${meta?.schemaVersion ?? '未知'})` };
    }
    if (meta.arch !== 'x86_64' && meta.arch !== 'aarch64') {
      return { ok: false, error: `部署包架构标识无效 (${meta.arch || '空'})` };
    }
    if (expectedArch && meta.arch !== expectedArch) {
      return { ok: false, error: `部署包架构为 ${meta.arch}，与当前虚拟机 (${expectedArch}) 不匹配` };
    }
    if (!Array.isArray(meta.kernels) || meta.kernels.length === 0) {
      return { ok: false, error: 'manifest.json 缺少预编译内核索引 (kernels)' };
    }

    let indexList;
    try {
      indexList = JSON.parse(decoder.decode(await entries.get('prebuilt/index.json').readBytes()));
    } catch {
      return { ok: false, error: 'prebuilt/index.json 解析失败，文件可能已损坏' };
    }
    if (!Array.isArray(indexList) || indexList.length === 0) {
      return { ok: false, error: 'prebuilt/index.json 内容为空' };
    }

    for (const libName of ['libdxcore.so', 'libd3d12.so', 'libd3d12core.so']) {
      const libBytes = await entries.get(`lib/${libName}`).readBytes();
      assertElfArch(libBytes, meta.arch, [3], `lib/${libName}`);
      const expectedHash = meta.libraries?.[libName];
      const actualHash = await computeSha256Hex(libBytes);
      if (expectedHash && actualHash && actualHash !== expectedHash) {
        return { ok: false, error: `运行库校验和失败：${libName}` };
      }
    }

    const probeBytes = await entries.get('guest/d3d12-compute').readBytes();
    assertElfArch(probeBytes, meta.arch, [2, 3], 'guest/d3d12-compute');
    const probeHash = await computeSha256Hex(probeBytes);
    if (meta.probeSha256 && probeHash && probeHash !== meta.probeSha256) {
      return { ok: false, error: '计算探针校验和失败：guest/d3d12-compute' };
    }

    const sampleKernels = meta.kernels.slice(0, 3);
    for (const kernelEntry of sampleKernels) {
      const modPath = `prebuilt/${meta.arch}/${kernelEntry.release}/dxgkrnl.ko`;
      const modItem = entries.get(modPath);
      if (!modItem) {
        return { ok: false, error: `缺少预编译内核模块：${modPath}` };
      }
      const modBytes = await modItem.readBytes();
      assertElfArch(modBytes, meta.arch, [1], modPath);
      const modHash = await computeSha256Hex(modBytes);
      if (kernelEntry.sha256 && modHash && modHash !== kernelEntry.sha256) {
        return { ok: false, error: `内核模块校验和失败：${kernelEntry.release}` };
      }
    }

    return {
      ok: true,
      arch: meta.arch,
      version: meta.version || '',
      kernelCount: meta.kernels.length
    };
  } catch (err) {
    return { ok: false, error: err?.message || '部署包校验失败，请确认压缩包完整有效' };
  }
}

function inspectLocalBundlePathOnly(pathStr, expectedArch) {
  const trimmed = String(pathStr || '').trim();
  const fileName = trimmed.split(/[\\/]/).pop() || '';
  if (!trimmed || !/\.zip$/i.test(fileName)) {
    return { ok: false, error: '部署包文件需为 .zip 压缩包' };
  }
  const lower = fileName.toLowerCase();
  if (!lower.includes('linuxpv') && !lower.includes('gpupv')) {
    return { ok: false, error: '无法识别为 linuxpv 部署包，请使用“浏览”选择有效 .zip 并核验内容' };
  }
  const hasArmHint = /(aarch64|arm64)/i.test(lower);
  const hasX64Hint = /(x86_64|amd64|x64)/i.test(lower);
  if (expectedArch === 'x86_64' && hasArmHint && !hasX64Hint) {
    return { ok: false, error: '部署包架构为 aarch64，与当前虚拟机 (x86_64) 不匹配' };
  }
  if (expectedArch === 'aarch64' && hasX64Hint && !hasArmHint) {
    return { ok: false, error: '部署包架构为 x86_64，与当前虚拟机 (aarch64) 不匹配' };
  }
  if (/(invalid|corrupt|broken|bad)/i.test(lower)) {
    return { ok: false, error: '部署包摘要校验失败或文件已损坏' };
  }
  return { ok: true };
}

function getDriverStepLabel(deployMode) {
  return deployMode === 'update-drivers' ? '升级驱动' : '安装驱动';
}

function getDeployStepsForMode(deployMode, targetOs, bundleSource = 'online', isNpu = false) {
  const assignStep = isNpu ? '添加 NPU' : '添加 GPU';
  if (deployMode === 'assign-only') {
    return ['参数调整', assignStep];
  }
  const baseSteps =
    deployMode === 'update-drivers'
      ? ['关闭虚拟机', '选择分区']
      : ['关闭虚拟机', '参数调整', assignStep, '选择分区'];
  if (targetOs === 'windows') {
    return [...baseSteps, getDriverStepLabel(deployMode)];
  }
  if (targetOs === 'linux') {
    return bundleSource === 'local'
      ? [...baseSteps, '选择部署包', '合成驱动', '挂载光盘']
      : [...baseSteps, '选择部署包', '下载驱动', '合成驱动', '挂载光盘'];
  }
  return baseSteps;
}

function getDeployActiveStepIdx(deployMode, decision, simIdx, targetOs, bundleSource = 'online', isNpu = false) {
  const steps = getDeployStepsForMode(deployMode, targetOs, bundleSource, isNpu);
  if (decision === 'Completed' || decision === 'CompletedSkipped' || decision === 'CompletedLinuxMount') {
    return steps.length;
  }
  if (Number.isInteger(simIdx) && simIdx >= 0) return Math.min(simIdx, steps.length - 1);
  if (deployMode === 'update-drivers') {
    return decision === 'PowerOff' ? 0 : 1;
  }
  if (deployMode === 'assign-only') {
    return 1;
  }
  if (decision === 'PowerOff') return 0;
  return 3;
}

export function renderGpuWorkbench(host, ctx) {
  const {
    state,
    vm,
    HOST_GPUS,
    INITIAL_GPU_PARTITIONS,
    INITIAL_GPU_ASSIGNMENTS,
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    renderDashboardSummary,
    showNotice,
    onLayoutNeeded,
    notifyParentGpuState
  } = ctx;

  const rerender = () => {
    renderGpuWorkbench(host, withFreshVmContext(ctx, vm));
    ctx.bindHostControls?.(host);
    notifyParentGpuState?.();
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  if (ctx.isLive) {
    const prevExp = new Map((state.gpuAssignmentsByVm[vm.id] || []).map((x) => [String(x.id || x.instanceId || ''), Boolean(x.expanded)]));
    state.gpuAssignmentsByVm[vm.id] = (Array.isArray(vm.gpus) ? vm.gpus : []).map((g) => ({
      ...g,
      expanded: prevExp.get(String(g.id || g.instanceId || '')) || false
    }));
  } else if (!state.gpuAssignmentsByVm[vm.id]) {
    state.gpuAssignmentsByVm[vm.id] = [];
  }
  const isNpuTab = ctx.deviceKind === 'npu';
  const matchesKind = (item) => (String(item?.deviceKind || 'gpu').toLowerCase() === 'npu') === isNpuTab;
  const allAssigns = state.gpuAssignmentsByVm[vm.id];
  const assigns = allAssigns.filter(matchesKind);
  const kindHostGpus = HOST_GPUS.filter(matchesKind);
  const variant = state.gpuVariant || 'tiles'; // 'expander' | 'tiles' | 'compact' | 'layered'
  const addBtnStyle = state.gpuAddBtnStyle || 'secondary-icon-text';
  const addPlacement = state.gpuAddPlacement || 'list-bottom-row'; // 'list-bottom-row' | 'below-right' | 'floating-fab' | 'tabs-right'
  const iconStyle = state.gpuIconStyle || 'vector';

  // =========================================================================
  // View 2: 选择宿主显卡 (Restrained WinUI 3)
  // =========================================================================
  const clearDeployTimer = () => {
    if (state.gpuDeployTimer) {
      clearTimeout(state.gpuDeployTimer);
      state.gpuDeployTimer = null;
    }
  };

  const resolveAfterScanDecision = () => {
    if (INITIAL_GPU_PARTITIONS.length === 0) {
      return 'FallbackOptions';
    }
    if (INITIAL_GPU_PARTITIONS.length === 1) {
      const only = INITIAL_GPU_PARTITIONS[0];
      if (!only.locked && (only.osType === 'Windows' || only.osType === 'Linux')) {
        state.gpuSelectedPartitionId = only.id;
        state.gpuDeployTargetOs = only.osType === 'Linux' ? 'linux' : 'windows';
        return only.osType === 'Linux' ? 'SelectBundle' : 'AutoWindows';
      }
    }
    return 'SelectPartition';
  };

  const isLiveMode = Boolean(ctx.isLive && ctx.serverAdapter);

  const mapLiveGpuSnapshot = (snap) => {
    if (!snap || typeof snap !== 'object') return;
    state.gpuDeployLiveSnap = snap;
    const rawState = String(snap.state ?? snap.State ?? '');
    const pending = snap.pendingDecision ?? snap.PendingDecision ?? null;
    const rawKind = String(pending?.kind ?? pending?.Kind ?? '');
    if (Array.isArray(snap.steps ?? snap.Steps)) {
      state.gpuDeployLiveSteps = (snap.steps ?? snap.Steps).map((s) => ({
        type: String(s.type ?? s.Type ?? ''),
        name: String(s.name ?? s.Name ?? '处理中'),
        description: String(s.description ?? s.Description ?? ''),
        status: String(s.status ?? s.Status ?? 'Pending')
      }));
    }
    const pct = snap.stepProgressPercent ?? snap.StepProgressPercent;
    state.gpuDeployProgressPct = Number.isFinite(Number(pct)) ? Number(pct) : null;
    state.gpuDeployBundleError = String(
      snap.bundleError ?? snap.BundleError ?? snap.cleanupError ?? snap.CleanupError ?? snap.error ?? snap.Error ?? ''
    );
    if (rawKind === 'PowerOff' || rawKind === '0') state.gpuDeployDecision = 'PowerOff';
    else if (rawKind === 'SelectPartition' || rawKind === '1') {
      state.gpuDeployDecision = 'SelectPartition';
      const parts = Array.isArray(pending?.partitions ?? pending?.Partitions) ? (pending.partitions ?? pending.Partitions) : [];
      state.gpuDeployLivePartitions = parts.map((p, idx) => {
        const rawBytes = p.sizeInBytes ?? p.SizeInBytes;
        return {
          id: String(p.id ?? p.Id ?? `part-${idx}`),
          title: `${String(p.osType ?? p.OsType ?? '未知')} 分区 ${p.partitionNumber ?? p.PartitionNumber ?? idx + 1}`,
          diskLabel: String(p.diskDisplayName ?? p.DiskDisplayName ?? ''),
          diskPath: String(p.diskPath ?? p.DiskPath ?? ''),
          partitionNumber: Number(p.partitionNumber ?? p.PartitionNumber ?? idx + 1),
          osType: String(p.osType ?? p.OsType ?? 'Other'),
          locked: Boolean(p.isBitLocker ?? p.IsBitLocker),
          sizeText: Number(rawBytes) > 0 ? `${(Number(rawBytes) / 1024 ** 3).toFixed(1)} GB` : '--'
        };
      });
      if (state.gpuDeployLivePartitions.length > 0 && !state.gpuDeployLivePartitions.some((p) => p.id === state.gpuSelectedPartitionId)) {
        state.gpuSelectedPartitionId = state.gpuDeployLivePartitions[0].id;
      }
    } else if (rawKind === 'DriverFallback' || rawKind === '2') state.gpuDeployDecision = 'FallbackOptions';
    else if (rawKind === 'SelectLinuxBundle' || rawKind === '3') {
      state.gpuDeployTargetOs = 'linux';
      state.gpuDeployDecision = 'SelectBundle';
    } else if (rawState === 'Completed' || rawState === '3') {
      if (snap.linuxIsoPath ?? snap.LinuxIsoPath) {
        state.gpuDeployTargetOs = 'linux';
        state.gpuDeployDecision = 'CompletedLinuxMount';
      } else {
        state.gpuDeployDecision = snap.isDriverSkipped || snap.IsDriverSkipped ? 'CompletedSkipped' : 'Completed';
      }
    } else if (rawState === 'CleanupRequired' || rawState === '6') {
      state.gpuDeployDecision = 'CleanupRequired';
    } else if (rawState === 'Failed' || rawState === '4') {
      state.gpuDeployDecision = 'Failed';
    } else if (rawState === 'Cancelled' || rawState === '5') {
      state.gpuDeployDecision = 'Cancelled';
    } else {
      state.gpuDeployDecision = 'Running';
    }
    rerender();
  };

  const startLiveGpuSession = async (pickedHostGpus, deployMode) => {
    const coreModeMap = { 'add-with-drivers': 'AddWithDrivers', 'assign-only': 'AddWithoutDrivers', 'update-drivers': 'UpdateDrivers' };
    if (state.gpuLiveSession?.release) {
      await state.gpuLiveSession.release().catch(() => {});
      state.gpuLiveSession = null;
    }
    state.gpuDeployMode = deployMode;
    state.gpuDeployTargetOs = null;
    state.gpuDeployProgressPct = null;
    state.gpuDeployProgressPhase = null;
    state.gpuDeployBundleError = '';
    state.gpuDeployLiveSnap = null;
    state.gpuDeployLiveSteps = null;
    state.gpuDeployLivePartitions = null;
    state.gpuDeployDecision = 'Running';
    state.gpuMode = 'deploy';
    rerender();
    try {
      const session = await ctx.serverAdapter.startGpuDeploymentSession({
        vmId: vm.id,
        vmName: vm.name,
        gpus: pickedHostGpus,
        mode: coreModeMap[deployMode] || 'AddWithDrivers',
        onSnapshot: mapLiveGpuSnapshot
      });
      state.gpuLiveSession = session;
      const finalSnap = await session.start();
      mapLiveGpuSnapshot(finalSnap);
      await ctx.refreshVm?.(vm.id);
      if (String(finalSnap?.state ?? finalSnap?.State ?? '') === 'Completed' && !(finalSnap?.linuxIsoPath ?? finalSnap?.LinuxIsoPath)) {
        await session.release().catch(() => {});
        state.gpuLiveSession = null;
        state.gpuMode = 'list';
        rerender();
        showNotice?.(
          deployMode === 'update-drivers' ? '已更新 GPU 驱动' : deployMode === 'assign-only' ? '已完成 GPU 分配' : '已完成 GPU 配置与驱动安装'
        );
      }
    } catch (err) {
      state.gpuDeployDecision = 'Failed';
      state.gpuDeployBundleError = err?.message || 'GPU 配置会话执行失败';
      rerender();
      showNotice?.(state.gpuDeployBundleError, 'error');
    }
  };

  const advanceDeploySimulation = () => {
    if (isLiveMode) return;
    clearDeployTimer();
    const mode = state.gpuDeployMode || 'add-with-drivers';
    const driverStepLabel = getDriverStepLabel(mode);
    const bundleSource = state.gpuLinuxBundleSource || 'online';
    const steps = getDeployStepsForMode(mode, state.gpuDeployTargetOs, bundleSource, isNpuTab);
    const curIdx = Number.isInteger(state.gpuDeploySimIdx) ? state.gpuDeploySimIdx : 0;
    const curLabel = steps[curIdx];

    if (curLabel === '关闭虚拟机' && vm.running) {
      state.gpuDeployDecision = 'PowerOff';
      rerender();
      return;
    }
    if (curLabel === '选择分区' && !state.gpuDeployPartitionResolved) {
      const nextDec = resolveAfterScanDecision();
      if (nextDec === 'SelectPartition' || nextDec === 'FallbackOptions') {
        state.gpuDeployDecision = nextDec;
        rerender();
        return;
      }
      state.gpuDeployPartitionResolved = true;
      if (nextDec === 'SelectBundle') {
        const linuxSteps = getDeployStepsForMode(mode, 'linux', bundleSource, isNpuTab);
        state.gpuDeploySimIdx = linuxSteps.indexOf('选择部署包');
        state.gpuDeployDecision = 'SelectBundle';
        rerender();
        return;
      }
      const winSteps = getDeployStepsForMode(mode, 'windows', 'online', isNpuTab);
      state.gpuDeploySimIdx = winSteps.indexOf(driverStepLabel);
      state.gpuDeployDecision = 'Running';
      rerender();
      advanceDeploySimulation();
      return;
    }

    if (curLabel === '下载驱动') {
      const curPct = Number.isFinite(state.gpuDeployProgressPct) ? state.gpuDeployProgressPct : 0;
      if (curPct < 100) {
        state.gpuDeployProgressPhase = 'download';
        state.gpuDeployTimer = setTimeout(() => {
          if (state.gpuMode !== 'deploy') return;
          state.gpuDeployProgressPct = Math.min(100, curPct + 25);
          rerender();
          advanceDeploySimulation();
        }, 160);
        return;
      }
    }

    if (curLabel === '合成驱动') {
      const curPct = Number.isFinite(state.gpuDeployProgressPct) ? state.gpuDeployProgressPct : 0;
      const isOnline = bundleSource === 'online';
      if (curPct < 100) {
        if (!state.gpuDeployProgressPhase) {
          state.gpuDeployProgressPhase = 'verify';
        }
        state.gpuDeployTimer = setTimeout(async () => {
          if (state.gpuMode !== 'deploy') return;
          if (!isOnline && state.gpuDeployProgressPhase === 'verify' && curPct >= 20) {
            const expectedArch = getVmExpectedLinuxArch(vm);
            const verifyRes = state.gpuLinuxLocalFile
              ? await inspectLocalLinuxPvBundle(state.gpuLinuxLocalFile, expectedArch)
              : inspectLocalBundlePathOnly(state.gpuLinuxLocalBundlePath, expectedArch);
            if (state.gpuMode !== 'deploy') return;
            if (!verifyRes.ok) {
              clearDeployTimer();
              state.gpuDeployProgressPct = null;
              state.gpuDeployProgressPhase = null;
              state.gpuDeployBundleError = verifyRes.error || '部署包校验失败';
              state.gpuDeployDecision = 'BundleVerifyFailed';
              rerender();
              return;
            }
          }
          let nextPct = curPct;
          if (curPct < 36) {
            state.gpuDeployProgressPhase = 'verify';
            nextPct = Math.min(36, curPct + 18);
          } else {
            state.gpuDeployProgressPhase = 'merge';
            nextPct = Math.min(100, (curPct < 40 ? 40 : curPct) + 20);
          }
          state.gpuDeployProgressPct = nextPct;
          rerender();
          advanceDeploySimulation();
        }, 160);
        return;
      }
    }

    state.gpuDeployTimer = setTimeout(() => {
      if (state.gpuMode !== 'deploy') return;
      const nextIdx = curIdx + 1;
      if (nextIdx >= steps.length) {
        if (mode === 'assign-only') {
          state.gpuDriverMismatch = true;
        } else {
          markVmGpuDriversDeployed(state.gpuAssignmentsByVm[vm.id], HOST_GPUS);
          state.gpuDriverMismatch = false;
        }
        if (state.gpuDeployTargetOs === 'linux') {
          clearDeployTimer();
          state.gpuDeployPendingFinish = null;
          state.gpuDeployProgressPct = null;
          state.gpuDeployProgressPhase = null;
          state.gpuDeployDecision = 'CompletedLinuxMount';
          rerender();
          return;
        }
        const finalDecision = state.gpuDeployPendingFinish || 'Completed';
        state.gpuDeployPendingFinish = null;
        state.gpuDeployDecision = finalDecision;
        if (finalDecision === 'Completed') {
          clearDeployTimer();
          state.gpuDeployProgressPct = null;
          state.gpuDeployProgressPhase = null;
          state.gpuDeployTargetOs = null;
          state.gpuMode = 'list';
          renderDashboardSummary();
          rerender();
          showNotice?.(
            mode === 'update-drivers'
              ? '已更新 GPU 驱动'
              : mode === 'assign-only'
                ? '已完成 GPU 分配'
                : '已完成 GPU 配置与驱动安装'
          );
          return;
        }
        rerender();
        return;
      }
      const nextStepLabel = steps[nextIdx];
      state.gpuDeployProgressPct = nextStepLabel === '下载驱动' || nextStepLabel === '合成驱动' ? 0 : null;
      state.gpuDeployProgressPhase =
        nextStepLabel === '下载驱动' ? 'download' : nextStepLabel === '合成驱动' ? 'verify' : null;
      state.gpuDeploySimIdx = nextIdx;
      state.gpuDeployDecision = 'Running';
      rerender();
      advanceDeploySimulation();
    }, 460);
  };

  if (state.gpuMode === 'select') {
    ctx.setPageTabsTrailingAction?.('', null);
    const assignedInstanceIds = new Set(assigns.map((a) => a.instanceId));
    const allowMultiGpu = true;
    const validIds = new Set(
      kindHostGpus
        .filter((g) => g.partitionable && !assignedInstanceIds.has(g.instanceId))
        .map((g) => g.id)
    );
    if (!Array.isArray(state.selectedHostGpuIds)) {
      state.selectedHostGpuIds = [];
    } else {
      state.selectedHostGpuIds = state.selectedHostGpuIds.filter((id) => validIds.has(id));
    }
    if (!allowMultiGpu && state.selectedHostGpuIds.length > 1) {
      state.selectedHostGpuIds = [state.selectedHostGpuIds[0]];
    }
    const selectedSet = new Set(state.selectedHostGpuIds);
    state.selectedHostGpuId = state.selectedHostGpuIds[0] || '';

    const sortedHostGpus = sortPickerByAvailability(kindHostGpus, (g) => {
      if (!g.partitionable) return 2;
      return assignedInstanceIds.has(g.instanceId) ? 1 : 0;
    });

    const hostRowsHtml = sortedHostGpus.length === 0
      ? renderStorageInlineBannerHtml({ severity: 'info', text: isNpuTab ? '未找到宿主机 NPU' : '未找到宿主机 GPU' })
      : sortedHostGpus.map((g) => {
          const alreadyAdded = g.partitionable && assignedInstanceIds.has(g.instanceId);
          const disabled = !g.partitionable || alreadyAdded;
          const sel = !disabled && selectedSet.has(g.id);
          const tagName = disabled ? 'div' : 'button';
          const rightNote = !g.partitionable
            ? `<span class="dev-picker-tag">不支持分区</span>`
            : alreadyAdded
              ? `<span class="dev-picker-tag">已添加</span>`
              : '';
          const boardVendor = resolveVendor(g);
          const selectorHtml = allowMultiGpu
            ? `<span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>`
            : `<span class="dev-radio"></span>`;

          return `
            <${tagName}
              class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
              ${disabled ? '' : `data-host-gpu="${escapeDeviceHtml(g.id)}" type="button"`}
            >
              ${selectorHtml}
              ${renderGpuIconBadgeHtml(g, iconStyle, 38)}
              <div style="min-width:0;">
                <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(g.name)}</div>
                <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                  ${escapeDeviceHtml(boardVendor)}
                </div>
              </div>
              ${rightNote}
            </${tagName}>
          `;
        }).join('');

    const canStartSetup = state.selectedHostGpuIds.length > 0;
    const disabledAttr = canStartSetup ? '' : 'disabled';
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="gpuBackListBtn" type="button">返回</button><div class="winui-split-btn accent ${canStartSetup ? '' : 'is-disabled'}" id="gpuStartDeploySplit"><button class="winui-split-main" id="gpuStartDeployBtn" type="button" ${disabledAttr}>开始配置</button><span class="winui-split-sep" aria-hidden="true"></span><button class="winui-split-drop" id="gpuStartDeployMenuBtn" type="button" aria-haspopup="menu" aria-expanded="false" aria-label="更多配置选项" ${disabledAttr}><span class="fi" style="font-size:10px;">&#xE70D;</span></button></div>`,
      null
    );

    host.innerHTML = `
      <div class="dev-stack">
        <div class="dev-picker-list">${hostRowsHtml}</div>
      </div>
    `;

    const closeGpuSplitMenu = () => {
      document.getElementById('gpuStartDeployMenu')?.remove();
      document.getElementById('gpuStartDeployMenuBtn')?.setAttribute('aria-expanded', 'false');
    };
    closeGpuSplitMenu();

    const startGpuDeploy = (deployMode) => {
      closeGpuSplitMenu();
      const pickedList = kindHostGpus.filter((g) => g.partitionable && selectedSet.has(g.id));
      if (!pickedList.length) return;
      if (isLiveMode) {
        void startLiveGpuSession(pickedList, deployMode);
        return;
      }
      const existing = [...(state.gpuAssignmentsByVm[vm.id] || [])];
      pickedList.forEach((picked, offset) => {
        const newAssign = {
          id: `gpu-${Date.now()}-${offset}`,
          deviceKind: picked.deviceKind || 'gpu',
          name: picked.name,
          manu: picked.manu,
          vendor: picked.vendor || picked.manu,
          memoryText: picked.memoryText || '未知',
          sharedMemoryText: picked.sharedMemoryText || '',
          memoryUsedText: picked.memoryUsedText || '',
          driverVersion: existing.find((x) => x.instanceId === picked.instanceId)?.driverVersion ?? null,
          instanceId: picked.instanceId,
          partitionPath: picked.partitionPath,
          expanded: false
        };
        const hitIdx = existing.findIndex((x) => x.instanceId === picked.instanceId);
        if (hitIdx >= 0) {
          existing[hitIdx] = { ...newAssign, id: existing[hitIdx].id };
        } else {
          existing.push(newAssign);
        }
      });
      state.gpuAssignmentsByVm[vm.id] = existing;
      state.gpuScenario = 'normal';
      state.gpuDeployMode = deployMode;
      state.gpuDeployTargetOs = null;
      state.gpuDeployPartitionResolved = false;
      state.gpuDeployPendingFinish = null;
      state.gpuDeployProgressPct = null;
      state.gpuDeployProgressPhase = null;
      state.gpuDeployBundleError = '';
      state.gpuDeploySimIdx = 0;
      state.gpuDeployDecision = 'Running';
      state.gpuMode = 'deploy';
      state.gpuLogExpanded = false;
      renderDashboardSummary();
      rerender();
      advanceDeploySimulation();
    };

    document.getElementById('gpuBackListBtn')?.addEventListener('click', () => {
      closeGpuSplitMenu();
      state.gpuMode = 'list';
      rerender();
    });
    host.querySelectorAll('[data-host-gpu]').forEach((el) => {
      el.addEventListener('click', () => {
        closeGpuSplitMenu();
        const gpuId = el.getAttribute('data-host-gpu');
        if (!gpuId) return;
        if (allowMultiGpu) {
          if (selectedSet.has(gpuId)) {
            state.selectedHostGpuIds = state.selectedHostGpuIds.filter((id) => id !== gpuId);
          } else {
            state.selectedHostGpuIds = [...state.selectedHostGpuIds, gpuId];
          }
        } else {
          state.selectedHostGpuIds = [gpuId];
        }
        state.selectedHostGpuId = state.selectedHostGpuIds[0] || '';
        rerender();
      });
    });
    document.getElementById('gpuStartDeployBtn')?.addEventListener('click', () => {
      startGpuDeploy('add-with-drivers');
    });
    document.getElementById('gpuStartDeployMenuBtn')?.addEventListener('click', (e) => {
      e.stopPropagation();
      const splitEl = document.getElementById('gpuStartDeploySplit');
      const dropBtn = document.getElementById('gpuStartDeployMenuBtn');
      if (!splitEl || !dropBtn || dropBtn.disabled) return;
      const existingMenu = document.getElementById('gpuStartDeployMenu');
      if (existingMenu) {
        closeGpuSplitMenu();
        return;
      }
      const flyout = document.createElement('div');
      flyout.id = 'gpuStartDeployMenu';
      flyout.className = 'winui-split-flyout';
      flyout.setAttribute('role', 'menu');
      flyout.innerHTML = `<button class="winui-split-flyout-item" id="gpuAssignOnlyBtn" type="button" role="menuitem"><span class="fi" style="font-size:14px;">&#xE710;</span><span>${isNpuTab ? '仅添加 NPU' : '仅添加 GPU'}</span></button>`;
      const mountRoot = splitEl.closest('.winui-window') || document.body;
      mountRoot.appendChild(flyout);
      const rect = splitEl.getBoundingClientRect();
      flyout.style.top = `${Math.round(rect.bottom + 4)}px`;
      flyout.style.left = `${Math.round(Math.max(8, rect.right - flyout.offsetWidth))}px`;
      dropBtn.setAttribute('aria-expanded', 'true');

      const cleanupListeners = () => {
        document.removeEventListener('mousedown', onOutsideMouseDown, true);
        document.removeEventListener('keydown', onEscapeKey, true);
      };
      const dismiss = () => {
        cleanupListeners();
        closeGpuSplitMenu();
      };
      const onOutsideMouseDown = (evt) => {
        if (flyout.contains(evt.target) || dropBtn.contains(evt.target)) return;
        dismiss();
      };
      const onEscapeKey = (evt) => {
        if (evt.key === 'Escape') dismiss();
      };
      document.addEventListener('mousedown', onOutsideMouseDown, true);
      document.addEventListener('keydown', onEscapeKey, true);

      flyout.querySelector('#gpuAssignOnlyBtn')?.addEventListener('click', () => {
        cleanupListeners();
        startGpuDeploy('assign-only');
      });
    });

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 3: 显卡配置与驱动部署工作台 (Restrained WinUI 3)
  // =========================================================================
  if (state.gpuMode === 'deploy') {
    ctx.setPageTabsTrailingAction?.('', null);
    const LINUX_GPUPV_SETUP_CMD = String(
      state.gpuDeployLiveSnap?.guestSetupCommand ??
      state.gpuDeployLiveSnap?.GuestSetupCommand ??
      ''
    ).trim() || 'sudo mount -L GPUPV /mnt && sudo sh /mnt/setup';
    const isStepKind = (liveStep, kindName, kindNumber) => {
      const t = String(liveStep?.type ?? '');
      return t === kindName || t === String(kindNumber);
    };
    const deployMode = state.gpuDeployMode || 'add-with-drivers';
    const driverStepLabel = getDriverStepLabel(deployMode);
    const decision = state.gpuDeployDecision || 'Running';
    const activeBundleSource = state.gpuLinuxBundleSource || 'online';
    const steps = isLiveMode && Array.isArray(state.gpuDeployLiveSteps) && state.gpuDeployLiveSteps.length > 0
      ? state.gpuDeployLiveSteps.map((s) => s.name)
      : getDeployStepsForMode(deployMode, state.gpuDeployTargetOs, activeBundleSource, isNpuTab);
    const activeIdx = isLiveMode && Array.isArray(state.gpuDeployLiveSteps)
      ? Math.max(0, state.gpuDeployLiveSteps.findIndex((s) => s.status === 'Running' || s.status === '1'))
      : getDeployActiveStepIdx(deployMode, decision, state.gpuDeploySimIdx, state.gpuDeployTargetOs, activeBundleSource, isNpuTab);
    const activePartitions = isLiveMode && Array.isArray(state.gpuDeployLivePartitions)
      ? state.gpuDeployLivePartitions
      : INITIAL_GPU_PARTITIONS;
    const isDone = decision === 'Completed' || decision === 'CompletedSkipped' || decision === 'CompletedLinuxMount';
    const liveAllowedActions = Array.isArray(state.gpuDeployLiveSnap?.allowedActions ?? state.gpuDeployLiveSnap?.AllowedActions)
      ? (state.gpuDeployLiveSnap?.allowedActions ?? state.gpuDeployLiveSnap?.AllowedActions).map((a) => String(a))
      : [];
    const canReconcileLive = isLiveMode && decision === 'CleanupRequired' && liveAllowedActions.some((a) => a === 'Reconcile' || a === '4');
    const canRetryCleanupLive = isLiveMode && decision === 'CleanupRequired' && liveAllowedActions.some((a) => a === 'RetryCleanup' || a === '3');

    let inlineActionsStep = '';
    let inlineActionsHtml = '';
    let inlineDecisionTargetStep = '';
    let inlineDecisionTargetKind = null;
    let decisionBoxHtml = '';
    let completionBoxHtml = '';

    if (decision === 'PowerOff') {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuDecisionCancelBtn" type="button">返回</button><button class="winui-btn accent" id="gpuDecisionPowerOffBtn" type="button">关机并继续</button>`,
        null
      );
    } else if (decision === 'FallbackOptions') {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuDecisionCancelBtn" type="button">返回</button><button class="winui-btn" id="gpuDecisionReselectPartBtn" type="button">重选分区</button><button class="winui-btn accent" id="gpuDecisionSkipDriversBtn" type="button">跳过驱动</button>`,
        null
      );
    } else if (decision === 'CleanupRequired') {
      const cleanupBtns = [
        canReconcileLive ? '<button class="winui-btn" id="gpuDeployReconcileBtn" type="button">核实状态</button>' : '',
        canRetryCleanupLive ? '<button class="winui-btn accent" id="gpuDeployRetryCleanupBtn" type="button">重试清理</button>' : ''
      ].filter(Boolean).join('');
      ctx.setPageTabsTrailingAction?.(cleanupBtns || `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">返回</button>`, null);
      const cleanupMsg = state.gpuDeployBundleError || '存在尚未完成的清理或待核实操作，请先核实状态或重试清理';
      completionBoxHtml = `
        <div class="dev-inline-decision">
          ${renderStorageInlineBannerHtml({ severity: 'error', text: cleanupMsg })}
        </div>
      `;
    } else {
      ctx.setPageTabsTrailingAction?.('', null);
    }
    if (decision === 'SelectPartition') {
      inlineDecisionTargetStep = '选择分区';
      inlineDecisionTargetKind = ['Driver', 3];
      const selectedPart = activePartitions.find((p) => p.id === state.gpuSelectedPartitionId) || activePartitions[0];
      const partRows = activePartitions.map((p, partIdx) => {
        const sel = (selectedPart?.id || '') === p.id;
        const isUnsupportedRow = !p.locked && p.osType !== 'Windows' && p.osType !== 'Linux';
        const badgeText = p.locked ? '需先解除 BitLocker' : isUnsupportedRow ? '不支持' : '';
        const helpText = p.locked
          ? '分区已加密，请开机关闭 BitLocker 后重试。'
          : isUnsupportedRow
            ? '仅支持未加密的 Windows 或 Linux 分区。'
            : '';
        const statusTag = badgeText
          ? `<span class="dev-picker-tag-wrap" data-stop-prop><span class="dev-picker-tag">${escapeDeviceHtml(badgeText)}</span><button class="setting-info-btn" style="width:22px;height:22px;min-width:22px;min-height:22px;padding:0;" data-info-desc="${escapeDeviceHtml(helpText)}" title="${escapeDeviceHtml(helpText)}" type="button"><span class="fi" style="font-size:13.5px;">&#xE946;</span></button></span>`
          : '';
        const partNumber = p.partitionNumber ?? partIdx + 1;
        const partSubtitle = `${p.diskLabel} 分区 ${partNumber}`;
        return `
          <div class="dev-picker-row ${sel ? 'is-selected' : ''}" data-gpu-part="${escapeDeviceHtml(p.id)}" ${p.diskPath ? `title="${escapeDeviceHtml(p.diskPath)}"` : ''}>
            <span class="dev-radio"></span>
            <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">${p.locked ? '&#xE72E;' : '&#xEDA2;'}</span>
            <div style="min-width:0;">
              <div style="font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(p.title)}</div>
              <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;">${escapeDeviceHtml(partSubtitle)}</div>
            </div>
            <div style="display:flex;align-items:center;gap:8px;">
              ${statusTag}
              <span class="dev-status-muted">${escapeDeviceHtml(p.sizeText)}</span>
            </div>
          </div>
        `;
      }).join('');

      const isUnsupported =
        !selectedPart || selectedPart.locked || (selectedPart.osType !== 'Windows' && selectedPart.osType !== 'Linux');

      decisionBoxHtml = `
        <div class="dev-inline-decision">
          <div class="dev-picker-list">${partRows}</div>
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">返回</button><button class="winui-btn accent" id="gpuDecisionPartNextBtn" type="button" ${isUnsupported ? 'disabled' : ''}>继续</button>`,
        null
      );
    } else if (decision === 'SelectBundle') {
      inlineDecisionTargetStep = '选择部署包';
      inlineDecisionTargetKind = ['SelectBundle', 4];
      const bundleSource = state.gpuLinuxBundleSource || 'online';
      const localPath = String(state.gpuLinuxLocalBundlePath || '').trim();
      const hasZipExt = localPath.length > 0 && /\.zip$/i.test(localPath);
      const rawInspect = state.gpuLinuxBundleInspect;
      const inspectState = isLiveMode
        ? (rawInspect && normalizeWowLocalPath(rawInspect.token) === normalizeWowLocalPath(localPath) ? rawInspect : null)
        : (state.gpuLinuxLocalFile ? rawInspect : null);
      let inspectBannerHtml = '';
      if (bundleSource === 'local') {
        if (localPath && !hasZipExt) {
          inspectBannerHtml = renderStorageInlineBannerHtml({ severity: 'error', text: '部署包文件需为 .zip 压缩包' });
        } else if (inspectState?.status === 'checking') {
          inspectBannerHtml = renderStorageInlineBannerHtml({ severity: 'info', text: '正在校验部署包…' });
        } else if (inspectState?.status === 'error') {
          inspectBannerHtml = renderStorageInlineBannerHtml({ severity: 'error', text: inspectState.error });
        } else if (inspectState?.status === 'valid') {
          const verSuffix = inspectState.version ? `，${inspectState.version}` : '';
          const modSuffix = Number.isFinite(inspectState.kernelCount) ? `，含 ${inspectState.kernelCount} 个内核模块` : '';
          inspectBannerHtml = renderStorageInlineBannerHtml({
            severity: 'success',
            text: `部署包校验通过（${inspectState.arch}${verSuffix}${modSuffix}）`
          });
        }
      }
      const bundleNextDisabled =
        bundleSource === 'local' &&
        (!hasZipExt || (isLiveMode ? inspectState?.status !== 'valid' : (inspectState ? inspectState.status !== 'valid' : false)));

      const sourceRowsHtml = `
        <div class="dev-picker-row ${bundleSource === 'online' ? 'is-selected' : ''}" data-gpu-bundle-src="online">
          <span class="dev-radio"></span>
          <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">&#xE753;</span>
          <div style="min-width:0;">
            <div style="display:flex;align-items:center;gap:6px;font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">在线获取</div>
            <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;">自动下载最新部署包</div>
          </div>
        </div>
        <div class="dev-picker-row ${bundleSource === 'local' ? 'is-selected' : ''}" data-gpu-bundle-src="local">
          <span class="dev-radio"></span>
          <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">&#xE8B7;</span>
          <div style="min-width:0;">
            <div style="display:flex;align-items:center;gap:6px;font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">本地文件</div>
            <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;">选择本地 .zip 部署包</div>
          </div>
        </div>
      `;

      const detailHtml =
        bundleSource === 'local'
          ? `
            <div class="dev-bundle-picker-sub">
              <div class="st-input-group">
                <input type="text" class="winui-textbox is-mono" id="gpuBundleLocalPathInput" value="${escapeDeviceHtml(state.gpuLinuxLocalBundlePath || '')}" placeholder="D:\\Downloads\\linuxpv-bundle-x86_64-v0.1.1.zip" />
                <button class="winui-btn" id="gpuBundleBrowseBtn" type="button">浏览</button>
                <input type="file" id="gpuBundleFileInput" accept=".zip" hidden />
              </div>
              <div id="gpuBundleInspectHost">${inspectBannerHtml}</div>
            </div>
          `
          : '';

      decisionBoxHtml = `
        <div class="dev-inline-decision">
          <div class="dev-picker-list">${sourceRowsHtml}</div>
          ${detailHtml}
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuBackPartitionFromBundleBtn" type="button">返回</button><button class="winui-btn accent" id="gpuBundleNextBtn" type="button" ${bundleNextDisabled ? 'disabled' : ''}>继续</button>`,
        null
      );
    } else if (decision === 'BundleVerifyFailed') {
      inlineDecisionTargetStep = '合成驱动';
      inlineDecisionTargetKind = ['SynthesizeBundle', 6];
      decisionBoxHtml = `
        <div class="dev-inline-decision">
          ${renderStorageInlineBannerHtml({ severity: 'error', text: state.gpuDeployBundleError || '部署包校验失败，请重新选择有效的 linuxpv 部署包' })}
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">返回列表</button><button class="winui-btn accent" id="gpuBundleRetryFromErrorBtn" type="button">返回重选</button>`,
        null
      );
    } else if (decision === 'CompletedLinuxMount') {
      completionBoxHtml = `
        <div class="dev-inline-decision" style="border-color:color-mix(in srgb, var(--VmAccentBrush) 35%, transparent);margin:0 0 2px 0;">
          <div style="font-size:12.5px;color:var(--TextFillColorSecondaryBrush);">启动虚拟机后，在终端运行以下命令完成驱动安装</div>
          <div class="dev-cmd-row">
            <div class="dev-cmd-box">
              <code class="dev-cmd-code">${escapeDeviceHtml(LINUX_GPUPV_SETUP_CMD)}</code>
              <button class="dt-kv-head-copy" data-copy="${escapeDeviceHtml(LINUX_GPUPV_SETUP_CMD)}" title="复制命令" aria-label="复制命令" type="button"><span class="fi" style="font-size:13px;">&#xE8C8;</span></button>
            </div>
          </div>
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuLinuxFinishBtn" type="button">返回</button>`,
        null
      );
    }

    const taskListHtml = (isLiveMode && Array.isArray(state.gpuDeployLiveSteps) && state.gpuDeployLiveSteps.length > 0
      ? state.gpuDeployLiveSteps.map((s) => s.name)
      : steps)
      .map((label, idx) => {
        const liveStep = isLiveMode && Array.isArray(state.gpuDeployLiveSteps) ? state.gpuDeployLiveSteps[idx] : null;
        const isSkipped = decision === 'CompletedSkipped' && (liveStep ? isStepKind(liveStep, 'Driver', 3) : label === driverStepLabel);
        const isRowError = liveStep
          ? liveStep.status === 'Failed' || liveStep.status === '3'
          : label === '合成驱动' && decision === 'BundleVerifyFailed';
        const displayLabel = label;
        const done = liveStep
          ? liveStep.status === 'Success' || liveStep.status === '2'
          : !isSkipped && !isRowError && (isDone || idx < activeIdx);
        const active = liveStep
          ? liveStep.status === 'Running' || liveStep.status === '1'
          : !isDone && !isRowError && idx === activeIdx;
        const isDownloadStep = liveStep ? isStepKind(liveStep, 'DownloadBundle', 5) : label === '下载驱动';
        const isSynthesizeStep = liveStep ? isStepKind(liveStep, 'SynthesizeBundle', 6) : label === '合成驱动';
        const showStepProgress =
          active && (isDownloadStep || isSynthesizeStep) && Number.isFinite(state.gpuDeployProgressPct);
        const stepPct = showStepProgress ? Math.max(0, Math.min(100, Math.round(state.gpuDeployProgressPct))) : 0;
        const stepPhaseLabel = liveStep?.description
          ? `${liveStep.description}`
          : isDownloadStep
            ? `${stepPct}%`
            : state.gpuDeployProgressPhase === 'verify'
              ? `校验部署包 ${stepPct}%`
              : `合成驱动 ${stepPct}%`;
        const rowErrorLabel = liveStep
          ? (liveStep.description || '执行失败')
          : '校验失败';
        const iconHtml = isSkipped
          ? '<span class="fi" style="font-size:15px;color:var(--TextFillColorTertiaryBrush);">&#xE738;</span>'
          : isRowError
            ? '<span class="fi" style="font-size:18px;color:#FF6B6B;">&#xEB90;</span>'
            : done
              ? '<span class="fi" style="font-size:18px;color:#3CCB5F;">&#xEC61;</span>'
              : active
                ? '<span class="dev-spinner" aria-hidden="true"></span>'
                : '<span class="fi" style="font-size:17px;color:var(--TextFillColorTertiaryBrush);">&#xEA3A;</span>';
        const rowRightHtml = isSkipped
          ? '<span class="dev-status-muted">已跳过</span>'
          : isRowError
            ? `<span class="dev-task-pct" style="color:#FF8A8A;">${escapeDeviceHtml(rowErrorLabel)}</span>`
            : showStepProgress
              ? `<span class="dev-task-pct">${escapeDeviceHtml(stepPhaseLabel)}</span>`
              : active && label === inlineActionsStep
                ? inlineActionsHtml
                : '';
        const progressBarHtml = showStepProgress
          ? `<div class="dev-task-progress"><div class="dev-task-progress-fill" style="width:${stepPct}%"></div></div>`
          : '';
        const matchesInlineTarget = liveStep && inlineDecisionTargetKind
          ? isStepKind(liveStep, inlineDecisionTargetKind[0], inlineDecisionTargetKind[1])
          : label === inlineDecisionTargetStep;
        const inlineHtml = matchesInlineTarget ? decisionBoxHtml : '';
        return `
          <div class="dev-task-row ${isRowError ? 'is-error' : active ? 'is-active' : done ? 'is-done' : 'is-pending'}">
            <div class="dev-task-icon">${iconHtml}</div>
            <div style="font-size:14.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);min-width:0;">${escapeDeviceHtml(displayLabel)}</div>
            ${rowRightHtml}
            ${progressBarHtml}
          </div>
          ${inlineHtml}
        `;
      })
      .join('');

    const hasHeaderAction = Boolean(
      decision === 'PowerOff' ||
        decision === 'FallbackOptions' ||
        decision === 'CleanupRequired' ||
        decision === 'SelectPartition' ||
        decision === 'SelectBundle' ||
        decision === 'BundleVerifyFailed' ||
        decision === 'CompletedLinuxMount'
    );
    if (!hasHeaderAction) {
      if (isDone) {
        ctx.setPageTabsTrailingAction?.(
          `<button class="winui-btn" id="gpuDecisionDoneBtn" type="button">返回</button>`,
          null
        );
      } else {
        ctx.setPageTabsTrailingAction?.(
          `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">返回</button>`,
          null
        );
      }
    }

    host.innerHTML = `
      <div class="dev-stack">
        ${completionBoxHtml}
        <div class="dev-task-list">${taskListHtml}</div>
      </div>
    `;

    const backToList = async () => {
      clearDeployTimer();
      if (state.gpuBundleInspectTimer) {
        clearTimeout(state.gpuBundleInspectTimer);
        state.gpuBundleInspectTimer = null;
      }
      if (isLiveMode && state.gpuLiveSession) {
        const s = state.gpuLiveSession;
        if (!isDone && decision !== 'Failed' && decision !== 'Cancelled' && decision !== 'CleanupRequired') {
          try {
            const cancelledSnap = await s.cancel();
            const cancelState = String(cancelledSnap?.state ?? cancelledSnap?.State ?? '');
            if (cancelState === 'CleanupRequired' || cancelState === '6' || cancelledSnap?.outcomeUnknown || cancelledSnap?.OutcomeUnknown) {
              mapLiveGpuSnapshot(cancelledSnap);
              showNotice?.('部署取消后仍有待核实或清理的资源，请先处理后再返回', 'warning');
              return;
            }
          } catch (err) {
            showNotice?.(err?.message || '取消部署失败，请重试', 'error');
            return;
          }
        }
        try {
          const released = await s.release({ throwOnError: true });
          if (released === false) {
            showNotice?.('释放部署会话失败，请先完成清理或核实状态', 'error');
            return;
          }
        } catch (err) {
          showNotice?.(err?.message || '释放部署会话失败，请先完成清理或核实状态', 'error');
          return;
        }
        state.gpuLiveSession = null;
      }
      state.gpuDeployTargetOs = null;
      state.gpuDeployPendingFinish = null;
      state.gpuDeployProgressPct = null;
      state.gpuDeployProgressPhase = null;
      state.gpuDeployBundleError = '';
      state.gpuDeployLiveSnap = null;
      state.gpuDeployLiveSteps = null;
      state.gpuDeployLivePartitions = null;
      state.gpuMode = 'list';
      renderDashboardSummary();
      rerender();
    };
    const runLiveCleanupAction = async (method, fallbackErr) => {
      if (!state.gpuLiveSession || typeof state.gpuLiveSession[method] !== 'function') return;
      state.gpuDeployDecision = 'Running';
      rerender();
      try {
        const nextSnap = await state.gpuLiveSession[method]();
        mapLiveGpuSnapshot(nextSnap);
        await ctx.refreshVm?.(vm.id);
      } catch (err) {
        state.gpuDeployDecision = 'CleanupRequired';
        state.gpuDeployBundleError = err?.message || fallbackErr;
        rerender();
      }
    };
    (document.getElementById('gpuDeployReconcileBtn') || host.querySelector('#gpuDeployReconcileBtn'))?.addEventListener('click', () => {
      void runLiveCleanupAction('reconcile', '核实部署状态失败');
    });
    (document.getElementById('gpuDeployRetryCleanupBtn') || host.querySelector('#gpuDeployRetryCleanupBtn'))?.addEventListener('click', () => {
      void runLiveCleanupAction('retryCleanup', '重试清理失败');
    });
    const submitLiveDecision = async (kind, payload) => {
      const pending = state.gpuDeployLiveSnap?.pendingDecision ?? state.gpuDeployLiveSnap?.PendingDecision;
      const reqId = pending?.id ?? pending?.Id;
      if (!state.gpuLiveSession || !reqId) return;
      state.gpuDeployDecision = 'Running';
      rerender();
      try {
        const nextSnap = await state.gpuLiveSession.submitDecision(reqId, kind, payload);
        mapLiveGpuSnapshot(nextSnap);
        await ctx.refreshVm?.(vm.id);
      } catch (err) {
        state.gpuDeployDecision = 'Failed';
        state.gpuDeployBundleError = err?.message || '提交 GPU 部署确认失败';
        rerender();
      }
    };
    (document.getElementById('gpuBackListFromDeployBtn') || host.querySelector('#gpuBackListFromDeployBtn'))?.addEventListener('click', () => void backToList());
    (document.getElementById('gpuDecisionCancelBtn') || host.querySelector('#gpuDecisionCancelBtn'))?.addEventListener('click', () => void backToList());
    (document.getElementById('gpuDecisionDoneBtn') || host.querySelector('#gpuDecisionDoneBtn'))?.addEventListener('click', () => void backToList());
    (document.getElementById('gpuLinuxFinishBtn') || host.querySelector('#gpuLinuxFinishBtn'))?.addEventListener('click', () => {
      void backToList();
      showNotice?.('已为 Linux 虚拟机挂载 GPUPV 光盘');
    });
    (document.getElementById('gpuDecisionPowerOffBtn') || host.querySelector('#gpuDecisionPowerOffBtn'))?.addEventListener('click', () => {
      if (isLiveMode && state.gpuLiveSession) {
        void submitLiveDecision('confirmation', { accepted: true });
        return;
      }
      vm.running = false;
      ctx.renderVmList?.();
      renderDashboardSummary();
      state.gpuDeployDecision = 'Running';
      state.gpuDeploySimIdx = (state.gpuDeploySimIdx ?? 1) + 1;
      rerender();
      advanceDeploySimulation();
    });
    (document.getElementById('gpuDecisionReselectPartBtn') || host.querySelector('#gpuDecisionReselectPartBtn'))?.addEventListener('click', () => {
      if (isLiveMode && state.gpuLiveSession) {
        void submitLiveDecision('backToPartitions', {});
        return;
      }
    });
    (document.getElementById('gpuDecisionSkipDriversBtn') || host.querySelector('#gpuDecisionSkipDriversBtn'))?.addEventListener('click', () => {
      if (isLiveMode && state.gpuLiveSession) {
        void submitLiveDecision('fallback', { action: 'SkipDriver' });
        return;
      }
    });
    host.querySelectorAll('[data-gpu-part]').forEach((row) => {
      row.addEventListener('click', (e) => {
        if (e.target.closest('.setting-info-btn, [data-stop-prop]')) return;
        state.gpuSelectedPartitionId = row.getAttribute('data-gpu-part');
        rerender();
      });
    });
    (document.getElementById('gpuDecisionPartNextBtn') || host.querySelector('#gpuDecisionPartNextBtn'))?.addEventListener('click', () => {
      const selectedPart = activePartitions.find((p) => p.id === state.gpuSelectedPartitionId) || activePartitions[0];
      if (isLiveMode && state.gpuLiveSession) {
        if (!selectedPart) return;
        void submitLiveDecision('partition', { partitionId: selectedPart.id });
        return;
      }
      state.gpuDeployPartitionResolved = true;
      if (selectedPart?.osType === 'Linux') {
        state.gpuDeployTargetOs = 'linux';
        state.gpuDeployBundleError = '';
        const linuxSteps = getDeployStepsForMode(deployMode, 'linux', state.gpuLinuxBundleSource || 'online', isNpuTab);
        state.gpuDeploySimIdx = linuxSteps.indexOf('选择部署包');
        state.gpuDeployDecision = 'SelectBundle';
        rerender();
        return;
      }
      state.gpuDeployTargetOs = 'windows';
      const winSteps = getDeployStepsForMode(deployMode, 'windows', 'online', isNpuTab);
      state.gpuDeployDecision = 'Running';
      state.gpuDeploySimIdx = winSteps.indexOf(driverStepLabel);
      rerender();
      advanceDeploySimulation();
    });
    host.querySelectorAll('[data-gpu-bundle-src]').forEach((row) => {
      row.addEventListener('click', () => {
        state.gpuLinuxBundleSource = row.getAttribute('data-gpu-bundle-src') || 'online';
        state.gpuDeployBundleError = '';
        rerender();
      });
    });
    const runLiveBundleInspect = async (bundlePath) => {
      const trimmed = String(bundlePath || '').trim();
      if (!isLiveMode || !trimmed || !/\.zip$/i.test(trimmed)) return;
      const normToken = normalizeWowLocalPath(trimmed);
      state.gpuLinuxBundleInspect = { status: 'checking', token: trimmed };
      rerender();
      try {
        const insp = await ctx.serverAdapter.inspectLinuxGpuPvBundle(trimmed);
        if (normalizeWowLocalPath(state.gpuLinuxLocalBundlePath) !== normToken) return;
        const version = insp?.version ?? insp?.Version ?? '';
        const arch = insp?.architecture ?? insp?.Architecture ?? '';
        const rawKernels = insp?.kernelCount ?? insp?.KernelCount;
        const kernelCount = Number.isFinite(Number(rawKernels)) ? Number(rawKernels) : undefined;
        state.gpuLinuxBundleInspect = insp && (version || arch)
          ? { status: 'valid', token: trimmed, arch: arch || 'x86_64', version, kernelCount }
          : { status: 'error', token: trimmed, error: insp?.error || '宿主机部署包校验失败' };
      } catch (err) {
        if (normalizeWowLocalPath(state.gpuLinuxLocalBundlePath) !== normToken) return;
        state.gpuLinuxBundleInspect = { status: 'error', token: trimmed, error: err?.message || '宿主机部署包校验失败' };
      }
      rerender();
    };
    const localInput = host.querySelector('#gpuBundleLocalPathInput');
    localInput?.addEventListener('input', (e) => {
      const val = e.target.value;
      state.gpuLinuxLocalBundlePath = val;
      state.gpuLinuxLocalFile = null;
      state.gpuLinuxBundleInspect = null;
      state.gpuDeployBundleError = '';
      if (state.gpuBundleInspectTimer) {
        clearTimeout(state.gpuBundleInspectTimer);
        state.gpuBundleInspectTimer = null;
      }
      const trimmed = val.trim();
      const valid = trimmed.length > 0 && /\.zip$/i.test(trimmed);
      const nextBtn = document.getElementById('gpuBundleNextBtn') || host.querySelector('#gpuBundleNextBtn');
      const inspectHost = host.querySelector('#gpuBundleInspectHost');
      if (nextBtn) nextBtn.disabled = isLiveMode ? true : !valid;
      if (inspectHost) {
        inspectHost.innerHTML =
          trimmed && !valid
            ? renderStorageInlineBannerHtml({ severity: 'error', text: '部署包文件需为 .zip 压缩包' })
            : isLiveMode && valid
              ? renderStorageInlineBannerHtml({ severity: 'info', text: '正在校验部署包…' })
              : '';
      }
      if (isLiveMode && valid) {
        state.gpuBundleInspectTimer = setTimeout(() => {
          state.gpuBundleInspectTimer = null;
          void runLiveBundleInspect(trimmed);
        }, 350);
      }
    });
    host.querySelector('#gpuBundleBrowseBtn')?.addEventListener('click', () => {
      if (isLiveMode && typeof ctx.openHostFsPicker === 'function') {
        void ctx.openHostFsPicker({
          title: '选择宿主机上的 Linux GPUPV 部署包 (.zip)',
          mode: 'file',
          ext: '.zip',
          initialPath: state.gpuLinuxLocalBundlePath || ''
        }).then(async (picked) => {
          if (!picked) return;
          if (state.gpuBundleInspectTimer) {
            clearTimeout(state.gpuBundleInspectTimer);
            state.gpuBundleInspectTimer = null;
          }
          state.gpuLinuxLocalBundlePath = picked;
          state.gpuDeployBundleError = '';
          await runLiveBundleInspect(picked);
        });
        return;
      }
      host.querySelector('#gpuBundleFileInput')?.click();
    });
    host.querySelector('#gpuBundleFileInput')?.addEventListener('change', (e) => {
      const file = e.target.files?.[0];
      if (!file) return;
      const inspectToken = `${file.name}:${file.size}:${file.lastModified}`;
      state.gpuLinuxLocalFile = file;
      state.gpuLinuxLocalBundlePath = file.name;
      state.gpuDeployBundleError = '';
      state.gpuLinuxBundleInspect = { status: 'checking', token: inspectToken };
      rerender();
      inspectLocalLinuxPvBundle(file, getVmExpectedLinuxArch(vm)).then((res) => {
        if (state.gpuLinuxBundleInspect?.token !== inspectToken) return;
        state.gpuLinuxBundleInspect = res.ok
          ? {
              status: 'valid',
              token: inspectToken,
              arch: res.arch,
              version: res.version,
              kernelCount: res.kernelCount
            }
          : { status: 'error', token: inspectToken, error: res.error };
        rerender();
      });
    });
    (document.getElementById('gpuBackPartitionFromBundleBtn') || host.querySelector('#gpuBackPartitionFromBundleBtn'))?.addEventListener('click', () => {
      clearDeployTimer();
      if (state.gpuBundleInspectTimer) {
        clearTimeout(state.gpuBundleInspectTimer);
        state.gpuBundleInspectTimer = null;
      }
      if (isLiveMode && state.gpuLiveSession) {
        void submitLiveDecision('backToPartitions', {});
        return;
      }
      state.gpuDeployTargetOs = null;
      state.gpuDeployPartitionResolved = false;
      state.gpuDeployProgressPct = null;
      state.gpuDeployProgressPhase = null;
      state.gpuDeployBundleError = '';
      const baseSteps = getDeployStepsForMode(deployMode, null, 'online', isNpuTab);
      state.gpuDeploySimIdx = baseSteps.indexOf('选择分区');
      state.gpuDeployDecision = 'SelectPartition';
      rerender();
    });
    (document.getElementById('gpuBundleRetryFromErrorBtn') || host.querySelector('#gpuBundleRetryFromErrorBtn'))?.addEventListener('click', () => {
      clearDeployTimer();
      state.gpuDeployProgressPct = null;
      state.gpuDeployProgressPhase = null;
      state.gpuDeployBundleError = '';
      const linuxSteps = getDeployStepsForMode(deployMode, 'linux', state.gpuLinuxBundleSource || 'online', isNpuTab);
      state.gpuDeploySimIdx = linuxSteps.indexOf('选择部署包');
      state.gpuDeployDecision = 'SelectBundle';
      rerender();
    });
    (document.getElementById('gpuBundleNextBtn') || host.querySelector('#gpuBundleNextBtn'))?.addEventListener('click', () => {
      const source = state.gpuLinuxBundleSource || 'online';
      if (isLiveMode && state.gpuLiveSession) {
        void submitLiveDecision('linuxBundle', {
          source: source === 'local' ? 'LocalFile' : 'Online',
          localBundlePath: source === 'local' ? (state.gpuLinuxLocalBundlePath || '').trim() : null
        });
        return;
      }
      const linuxSteps = getDeployStepsForMode(deployMode, 'linux', source, isNpuTab);
      const nextStep = source === 'online' ? '下载驱动' : '合成驱动';
      state.gpuDeployBundleError = '';
      state.gpuDeployDecision = 'Running';
      state.gpuDeploySimIdx = linuxSteps.indexOf(nextStep);
      state.gpuDeployProgressPct = 0;
      state.gpuDeployProgressPhase = source === 'online' ? 'download' : 'verify';
      rerender();
      advanceDeploySimulation();
    });
    host.querySelector('#gpuDecisionBackPartBtn')?.addEventListener('click', () => {
      state.gpuDeployTargetOs = null;
      state.gpuDeployPartitionResolved = false;
      state.gpuDeployDecision = 'SelectPartition';
      rerender();
    });
    host.querySelector('#gpuDecisionWinInjectBtn')?.addEventListener('click', () => {
      markVmGpuDriversDeployed(state.gpuAssignmentsByVm[vm.id], HOST_GPUS);
      state.gpuDriverMismatch = false;
      state.gpuDeployDecision = 'Completed';
      showNotice('已完成 Windows 驱动注入');
      backToList();
    });

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: 主视图 — 极净无技术术语、聚焦显卡自身（第一行直接对齐左侧导航）
  // =========================================================================
  const openSelect = () => {
    state.gpuMode = 'select';
    rerender();
  };

  if (addPlacement === 'tabs-right') {
    ctx.setPageTabsTrailingAction?.(renderAddGpuButtonHtml(addBtnStyle, { compact: true, isNpu: isNpuTab }), openSelect);
  } else {
    ctx.setPageTabsTrailingAction?.('', null);
  }

  let emptyCardHtml = '';
  if (addPlacement === 'list-bottom-row') {
    emptyCardHtml = renderAddGpuRowCardHtml(addBtnStyle, true, isNpuTab);
  } else {
    const devNoun = isNpuTab ? 'NPU' : '显卡';
    const emptySub =
      addPlacement === 'floating-fab'
        ? `点击右下角悬浮按钮添加宿主机${devNoun}`
        : addPlacement === 'tabs-right'
          ? `点击右上角按钮添加宿主机${devNoun}`
          : isNpuTab
            ? '添加宿主机 NPU 以启用硬件神经网络加速'
            : '添加宿主机显卡以启用硬件图形加速';
    const emptyRightHtml = addPlacement === 'below-right' ? renderAddGpuButtonHtml(addBtnStyle, { isNpu: isNpuTab }) : '';
    const emptyIconHtml = isNpuTab ? renderNpuIconSvg(18) : '<span class="fi">&#xF211;</span>';
    emptyCardHtml = `
      <div class="dev-empty-row">
        <div style="display:flex;align-items:center;gap:12px;">
          <div class="tc-head-icon-box">${emptyIconHtml}</div>
          <div>
            <div style="font-size:14px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">未添加${devNoun}</div>
            <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);">${emptySub}</div>
          </div>
        </div>
        ${emptyRightHtml}
      </div>
    `;
  }

  let cardsHtml = '';
  const cardGap = variant === 'compact' ? 8 : variant === 'layered' ? 12 : 10;

  if (assigns.length === 0) {
    cardsHtml = emptyCardHtml;
  } else if (variant === 'expander') {
    cardsHtml = assigns
      .map((g, idx) => {
        const expanded = g.expanded === true;
        const drv = resolveGpuDriverDisplay(g, HOST_GPUS, state.gpuDriverMismatch, isLiveMode);
        const memInfo = resolveDeviceMemoryDisplay(g);
        const rows = [
          { k: '芯片厂商', v: resolveManu(g), copy: resolveManu(g) },
          { k: '板卡厂商', v: resolveVendor(g), copy: resolveVendor(g) },
          { k: '驱动版本', v: drv.driverText, copy: drv.copyValue },
          { k: memInfo.title, v: memInfo.value, copy: memInfo.copy },
          { k: '设备实例', v: g.instanceId || '--', copy: g.instanceId || '' }
        ]
          .map(
            (r) => `
                <div class="dev-a-kv-row">
                  <span class="dev-a-kv-lbl">${r.k}</span>
                  <span class="dev-a-kv-val" title="${escapeDeviceHtml(r.v)}">${escapeDeviceHtml(r.v)}</span>
                  ${
                    r.copy
                      ? `<button class="dt-kv-head-copy" data-copy="${escapeDeviceHtml(r.copy)}" title="复制：${escapeDeviceHtml(r.copy)}" type="button"><span class="fi" style="font-size:11.5px;">&#xE8C8;</span></button>`
                      : '<span></span>'
                  }
                </div>
              `
          )
          .join('');

        return `
                <div class="winui-expander ${expanded ? 'expanded' : ''}">
                  <div class="winui-expander-header" data-gpu-toggle="${idx}">
                    <div style="display:grid;grid-template-columns:auto minmax(0,1fr) auto;column-gap:14px;align-items:center;">
                      ${renderGpuIconBadgeHtml(g, iconStyle, 36)}
                      <span style="font-size:15px;font-weight:500;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeDeviceHtml(g.name)}</span>
                      <div style="display:flex;gap:8px;" data-stop-prop>
                        <button class="winui-btn" data-gpu-update="${idx}" type="button">升级驱动</button>
                        <button class="winui-btn" data-gpu-remove="${idx}" type="button">移除</button>
                      </div>
                    </div>
                    <span class="fi winui-expander-chevron">${expanded ? '&#xE70E;' : '&#xE70D;'}</span>
                  </div>
                  ${expanded ? `<div class="winui-expander-body"><div class="dev-a-kv-list">${rows}</div></div>` : ''}
                </div>
              `;
      })
      .join('');
  } else if (variant === 'tiles') {
    cardsHtml = assigns
      .map((g, idx) => {
        const expanded = g.expanded === true;
        const { hostDriver, hasDriverUpdate, driverText, copyValue } = resolveGpuDriverDisplay(
          g,
          HOST_GPUS,
          state.gpuDriverMismatch,
          isLiveMode
        );
        const memInfo = resolveDeviceMemoryDisplay(g);
        const kvItems = [
          renderTitleFirstKvItemHtml({ title: '芯片厂商', stateText: resolveManu(g), copyVal: resolveManu(g) }),
          renderTitleFirstKvItemHtml({ title: '板卡厂商', stateText: resolveVendor(g), copyVal: resolveVendor(g) }),
          renderTitleFirstKvItemHtml({ title: '驱动版本', stateText: driverText, copyVal: copyValue }),
          renderTitleFirstKvItemHtml({ title: memInfo.title, stateText: memInfo.value, copyVal: memInfo.copy }),
          renderTitleFirstKvItemHtml({ title: '设备实例路径', stateText: g.instanceId || '--', copyVal: g.instanceId || '', wide: true })
        ].join('');

        return `
                <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
                  <div class="dev-b-head" data-gpu-toggle="${idx}">
                    ${renderGpuIconBadgeHtml(g, iconStyle, 38)}
                    <div class="dev-b-identity">
                      <div class="dev-b-title">${escapeDeviceHtml(g.name)}</div>
                    </div>
                    <div class="dev-b-actions" data-stop-prop>
                      ${
                        hasDriverUpdate
                          ? `<button class="round-icon-btn ${state.gpuUpdateColor === 'accent' ? 'accent-glyph' : state.gpuUpdateColor === 'red' ? 'red-glyph' : ''}" title="${g.guestDriver ? `更新驱动（宿主机新版本 ${escapeDeviceHtml(hostDriver)}）` : `安装/更新驱动（宿主机版本 ${escapeDeviceHtml(hostDriver)}）`}" data-gpu-update="${idx}" type="button">${renderUpdateIconSvg(state.gpuUpdateIcon || 'upgrade-base', 15)}<span class="round-icon-dot" aria-hidden="true"></span></button>`
                          : ''
                      }
                      <button class="round-icon-btn" title="${isNpuTab ? '移除 NPU' : '移除 GPU'}" data-gpu-remove="${idx}" type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xF34D;</span></button>
                      <span class="dev-b-chevron"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></span>
                    </div>
                  </div>
                  ${expanded ? `<div class="dev-b-body"><div class="dt-kv-grid is-title-first is-2col">${kvItems}</div></div>` : ''}
                </div>
              `;
      })
      .join('');
  } else if (variant === 'compact') {
    cardsHtml = assigns
      .map((g, idx) => {
        const drv = resolveGpuDriverDisplay(g, HOST_GPUS, state.gpuDriverMismatch, isLiveMode);
        const expanded = g.expanded === true;
        const memInfo = resolveDeviceMemoryDisplay(g);
        const body = expanded
          ? `
                  <div class="dev-c-kv-4col">
                    <div class="dev-c-kv-cell"><span class="dev-c-kv-lbl">芯片厂商</span><span class="dev-c-kv-val">${escapeDeviceHtml(resolveManu(g))}</span></div>
                    <div class="dev-c-kv-cell"><span class="dev-c-kv-lbl">板卡厂商</span><span class="dev-c-kv-val">${escapeDeviceHtml(resolveVendor(g))}</span></div>
                    <div class="dev-c-kv-cell"><span class="dev-c-kv-lbl">驱动版本</span><span class="dev-c-kv-val">${escapeDeviceHtml(drv.driverText)}</span></div>
                    <div class="dev-c-kv-cell"><span class="dev-c-kv-lbl">${memInfo.title}</span><span class="dev-c-kv-val">${escapeDeviceHtml(memInfo.value)}</span></div>
                  </div>
                  <div class="dev-c-path-row">
                    <span class="dev-c-kv-lbl">实例路径</span>
                    <span class="dev-c-kv-val tc-mid-fit" style="font-family:Consolas,monospace;font-size:12px;" title="${escapeDeviceHtml(g.instanceId)}">${escapeDeviceHtml(g.instanceId)}</span>
                    <button class="dt-kv-head-copy" data-copy="${escapeDeviceHtml(g.instanceId)}" title="复制实例路径" type="button">
                      <span class="fi" style="font-size:11.5px;">&#xE8C8;</span>
                    </button>
                  </div>
                `
          : '';

        return `
                <div class="dev-c-card ${expanded ? 'is-expanded' : ''}">
                  <div class="dev-c-head" data-gpu-toggle="${idx}">
                    ${renderGpuIconBadgeHtml(g, iconStyle, 28)}
                    <div class="dev-c-title-inline">
                      <span class="dev-c-name">${escapeDeviceHtml(g.name)}</span>
                      <span class="dev-c-spec">${escapeDeviceHtml(drv.guestDriver)}</span>
                    </div>
                    <div style="display:inline-flex;align-items:center;gap:4px;" data-stop-prop>
                      <button class="round-icon-btn" title="升级驱动" data-gpu-update="${idx}" type="button">
                        <span class="fi" style="font-size:14px;">&#xE777;</span>
                      </button>
                      <button class="round-icon-btn" title="${isNpuTab ? '移除 NPU' : '移除 GPU'}" data-gpu-remove="${idx}" type="button">
                        <span class="fi" style="font-size:14px;">&#xE74D;</span>
                      </button>
                      <span class="dev-b-chevron" style="margin-left:2px;"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></span>
                    </div>
                  </div>
                  ${body}
                </div>
              `;
      })
      .join('');
  } else {
    cardsHtml = assigns
      .map((g, idx) => {
        const drv = resolveGpuDriverDisplay(g, HOST_GPUS, state.gpuDriverMismatch, isLiveMode);
        return `
                <div class="dev-d-card">
                  <div class="dev-d-head">
                    ${renderGpuIconBadgeHtml(g, iconStyle, 34)}
                    <span style="font-size:15px;font-weight:400;overflow:hidden;text-overflow:ellipsis;white-space:nowrap;">${escapeDeviceHtml(g.name)}</span>
                    <div class="dev-toolbar-actions">
                      <button class="winui-btn" data-gpu-update="${idx}" type="button">升级驱动</button>
                      <button class="winui-btn" data-gpu-remove="${idx}" type="button">移除</button>
                    </div>
                  </div>
                  <div class="dev-d-body">
                    <div class="dev-d-grid">
                      <div class="dev-d-field">
                        <span class="dev-d-lbl">芯片厂商</span>
                        <span class="dev-d-val">${escapeDeviceHtml(resolveManu(g))}</span>
                      </div>
                      <div class="dev-d-field">
                        <span class="dev-d-lbl">板卡厂商</span>
                        <span class="dev-d-val">${escapeDeviceHtml(resolveVendor(g))}</span>
                      </div>
                      <div class="dev-d-field">
                        <span class="dev-d-lbl">宿主专用显存</span>
                        <span class="dev-d-val">${escapeDeviceHtml(g.memoryText || '--')}</span>
                      </div>
                      <div class="dev-d-field">
                        <span class="dev-d-lbl">驱动版本</span>
                        <span class="dev-d-val">${escapeDeviceHtml(drv.driverText)}</span>
                      </div>
                      <div class="dev-d-field is-wide">
                        <span class="dev-d-lbl">
                          <span>设备实例路径</span>
                          <button class="dt-kv-head-copy" data-copy="${escapeDeviceHtml(g.instanceId)}" title="复制实例路径" type="button">
                            <span class="fi" style="font-size:11.5px;">&#xE8C8;</span>
                          </button>
                        </span>
                        <span class="dev-d-val tc-mid-fit" title="${escapeDeviceHtml(g.instanceId)}">${escapeDeviceHtml(g.instanceId)}</span>
                      </div>
                    </div>
                  </div>
                </div>
              `;
      })
      .join('');
  }

  let leadingPlacementHtml = '';
  let trailingPlacementHtml = '';
  if (addPlacement === 'list-bottom-row' && assigns.length > 0) {
    leadingPlacementHtml = renderAddGpuRowCardHtml(addBtnStyle, false, isNpuTab);
  } else if (addPlacement === 'below-right' && assigns.length > 0) {
    trailingPlacementHtml = `<div class="dev-bottom-actions">${renderAddGpuButtonHtml(addBtnStyle, { isNpu: isNpuTab })}</div>`;
  }

  const fabDockHtml =
    addPlacement === 'floating-fab'
      ? `<div class="dev-fab-dock">${renderAddGpuButtonHtml(addBtnStyle, { fab: true, isNpu: isNpuTab })}</div>`
      : '';

  host.innerHTML = `
    <div class="dev-stack ${addPlacement === 'floating-fab' ? 'has-floating-fab' : ''}">
      <div style="display:flex;flex-direction:column;gap:${cardGap}px;">
        ${leadingPlacementHtml}
        ${cardsHtml}
        ${trailingPlacementHtml}
      </div>
      ${fabDockHtml}
    </div>
  `;

  // Event Bindings
  host.querySelectorAll('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });
  host.querySelectorAll('[data-gpu-toggle]').forEach((hdr) => {
    hdr.addEventListener('click', () => {
      const idx = Number(hdr.getAttribute('data-gpu-toggle'));
      if (assigns[idx]) {
        assigns[idx].expanded = !(assigns[idx].expanded === true);
        rerender();
      }
    });
  });

  host.querySelector('#gpuOpenSelectBtn')?.addEventListener('click', openSelect);

  host.querySelectorAll('[data-gpu-update]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (isLiveMode) {
        const idx = Number(btn.getAttribute('data-gpu-update'));
        const item = assigns[idx];
        const targetKey = normalizeWowGpuKey(item?.instanceId);
        const hostGpu = targetKey
          ? HOST_GPUS.find((hg) => hg.instanceId && normalizeWowGpuKey(hg.instanceId) === targetKey)
          : null;
        if (!hostGpu) {
          showNotice?.('未找到对应的宿主机设备信息', 'error');
          return;
        }
        void startLiveGpuSession([hostGpu], 'update-drivers');
        return;
      }
      state.gpuDeployMode = 'update-drivers';
      state.gpuDeployTargetOs = null;
      state.gpuDeployPartitionResolved = false;
      state.gpuDeployPendingFinish = null;
      state.gpuDeployProgressPct = null;
      state.gpuDeployProgressPhase = null;
      state.gpuDeployBundleError = '';
      state.gpuDeploySimIdx = 0;
      state.gpuDeployDecision = 'Running';
      state.gpuMode = 'deploy';
      rerender();
      advanceDeploySimulation();
    });
  });

  host.querySelectorAll('[data-gpu-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const idx = Number(btn.getAttribute('data-gpu-remove'));
      const removed = assigns[idx];
      const removedName = removed?.name || removed?.title || (isNpuTab ? 'NPU' : 'GPU');
      if (isLiveMode && removed) {
        try {
          btn.disabled = true;
          await ctx.serverAdapter.removeVmGpu(vm.id, removed);
          await ctx.refreshVm?.(vm.id);
          renderDashboardSummary();
          rerender();
          showNotice(`${isNpuTab ? '已移除 NPU' : '已移除 GPU'}：${removedName}`);
        } catch (err) {
          btn.disabled = false;
          showNotice(err?.message || `移除${isNpuTab ? ' NPU' : ' GPU'} 失败`, 'error');
        }
        return;
      }
      const fullIdx = allAssigns.indexOf(removed);
      if (fullIdx >= 0) allAssigns.splice(fullIdx, 1);
      renderDashboardSummary();
      rerender();
      showNotice(`${isNpuTab ? '已移除 NPU' : '已移除 GPU'}：${removedName}`);
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}

/* ============================================================================
 * Storage Workbench (Aligned 1:1 with GPU-PV Restrained WinUI 3 Vocabulary)
 * ============================================================================ */

function getStorageControllerTypes(generation, running, driveType) {
  if (generation !== 1) return ['SCSI'];
  if (driveType === 'DvdDrive') return ['IDE'];
  return running ? ['SCSI'] : ['IDE', 'SCSI'];
}

function getStorageControllerNumbers(controllerType) {
  const count = controllerType === 'IDE' ? 2 : 4;
  return Array.from({ length: count }, (_, i) => i);
}

function getAvailableStorageLocations(controllerType, controllerNumber, items) {
  const limit = controllerType === 'IDE' ? 2 : 64;
  const used = new Set(
    (items || [])
      .filter((x) => x.controllerType === controllerType && Number(x.controllerNumber) === Number(controllerNumber))
      .map((x) => Number(x.controllerLocation))
  );
  const avail = [];
  for (let i = 0; i < limit; i++) {
    if (!used.has(i)) avail.push(i);
  }
  return avail;
}

function planBestStorageSlot(generation, running, driveType, items) {
  const types = getStorageControllerTypes(generation, running, driveType);
  for (const type of types) {
    for (const num of getStorageControllerNumbers(type)) {
      const locs = getAvailableStorageLocations(type, num, items);
      if (locs.length > 0) {
        return { controllerType: type, controllerNumber: num, location: locs[0] };
      }
    }
  }
  return null;
}

function ensureSelectedStorageSlot(form, generation, running, driveType, items) {
  const types = getStorageControllerTypes(generation, running, driveType);
  if (!types.includes(form.controllerType)) form.controllerType = types[0];
  const numbers = getStorageControllerNumbers(form.controllerType);
  if (!numbers.includes(Number(form.controllerNumber))) form.controllerNumber = numbers[0];
  let locs = getAvailableStorageLocations(form.controllerType, form.controllerNumber, items);
  if (locs.length === 0) {
    const bestNum = numbers.find((n) => getAvailableStorageLocations(form.controllerType, n, items).length > 0);
    if (bestNum !== undefined) {
      form.controllerNumber = bestNum;
      locs = getAvailableStorageLocations(form.controllerType, form.controllerNumber, items);
    }
  }
  if (!locs.includes(Number(form.location))) {
    form.location = locs.length > 0 ? locs[0] : 0;
  }
  return { types, numbers, locs };
}

function formatStorageFileName(pathStr, fallback) {
  if (!pathStr) return fallback;
  const parts = String(pathStr).replace(/\//g, '\\').split('\\').filter(Boolean);
  return parts[parts.length - 1] || fallback;
}

function normalizeVirtualDiskType(item) {
  return normalizeStorageVhdMeta(item);
}

function normalizePhysicalDrivePath(item) {
  const raw = String(item?.path || '').trim();
  const num = Number(item?.diskNumber);
  if (Number.isFinite(num) && (!raw || /^PhysicalDisk\s+\d+$/i.test(raw))) {
    return `\\\\.\\PhysicalDrive${num}`;
  }
  return raw;
}

function inferVirtualDiskLockFromPath(pathStr) {
  const raw = String(pathStr || '').trim();
  if (!raw) return { kind: 'none', detail: '' };
  if (/(?:missing|notfound|丢失)/i.test(raw)) {
    return { kind: 'missing', detail: '' };
  }
  if (/(?:host[-_]?mounted|mounted)/i.test(raw)) {
    return { kind: 'host-mounted', detail: '宿主机磁盘管理器' };
  }
  if (/(?:in[-_]?use|locked[-_]?vm|vm[-_]?locked)/i.test(raw)) {
    return { kind: 'locked-vm', detail: 'Win11-Prod' };
  }
  if (/(?:locked|busy)/i.test(raw)) {
    return { kind: 'locked-process', detail: 'wslservice.exe' };
  }
  if (/(?:parent[-_]?dep|has[-_]?child|shared[-_]?parent)/i.test(raw)) {
    return { kind: 'parent-in-use', detail: 'win11_dev_diff.vhdx' };
  }
  return { kind: 'none', detail: '' };
}

function resolveVirtualDiskLockInfo(item, items = []) {
  const explicit = String(item?.lockState || '').trim();
  let kind = explicit;
  let detail = String(item?.lockDetail || '').trim();
  if (!kind) {
    const inferred = inferVirtualDiskLockFromPath(item?.path);
    kind = inferred.kind;
    if (!detail) detail = inferred.detail;
  }
  if (kind === 'none' && Array.isArray(items) && item?.path) {
    const selfLower = String(item.path).trim().toLowerCase();
    const dependentChild = items.find(
      (other) =>
        other &&
        other.id !== item.id &&
        String(other.parentPath || '').trim().toLowerCase() === selfLower
    );
    if (dependentChild) {
      kind = 'parent-in-use';
      detail = dependentChild.displayName || formatStorageFileName(dependentChild.path, '子差异磁盘');
    }
  }
  return { kind: kind || 'none', detail };
}

function resolveStorageTypeMeta(item, items = []) {
  const isDvd = item.driveType === 'DvdDrive';
  const isPhysical = item.diskType === 'Physical';
  const isStale = isPhysical && Boolean(item.isPassthroughStale);
  const resolvedPath = isPhysical && !isDvd ? normalizePhysicalDrivePath(item) : String(item.path || '').trim();
  const hasPath = Boolean(resolvedPath);
  const isEmptyOptical = isDvd && !isPhysical && !hasPath;
  const glyph = isDvd ? '&#xE958;' : '&#xEC59;';
  const slotDisplay = `${item.controllerType} ${item.controllerNumber}:${item.controllerLocation}`;
  const slotDetailDisplay = `${item.controllerType} 控制器 ${item.controllerNumber}（位置 ${item.controllerLocation}）`;

  const subParts = [];
  let sourceLabel = '虚拟磁盘';
  let diskTypeLabel = '';
  let isDifferencing = false;
  let sizeDisplay = item.sizeText || '';
  let serialText = '';
  let parentPath = '';
  let pathText = resolvedPath;
  let fileStatusText = '';

  if (isPhysical && isDvd) {
    sourceLabel = '物理光驱';
    sizeDisplay = item.sizeText && item.sizeText !== '物理光驱' ? item.sizeText : '';
    serialText = String(item.serialNumber || '').trim();
    pathText = resolvedPath || '\\\\.\\CDROM0';
    if (sizeDisplay) subParts.push(sizeDisplay);
  } else if (isPhysical) {
    sourceLabel = '宿主机物理设备';
    diskTypeLabel = '物理直通';
    sizeDisplay = item.sizeText || '容量未知';
    serialText = String(item.serialNumber || '').trim();
    subParts.push(sizeDisplay);
    if (isStale) subParts.push('直通引用失效');
  } else if (isDvd) {
    sourceLabel = isEmptyOptical ? '空光驱' : '虚拟介质文件';
    diskTypeLabel = '虚拟光驱';
    sizeDisplay = isEmptyOptical ? '' : (item.sizeText || '');
    if (isEmptyOptical) {
      subParts.push('未挂载');
    } else if (sizeDisplay) {
      subParts.push(sizeDisplay);
    }
  } else {
    sourceLabel = '虚拟介质文件';
    const vhdMeta = normalizeVirtualDiskType(item);
    diskTypeLabel = vhdMeta.label;
    isDifferencing = vhdMeta.vhdType === 'Differencing';
    parentPath = String(item.parentPath || '').trim();
    const capText = String(item.capacityText || '').trim();
    if (item.sizeText && capText && item.sizeText !== capText) {
      sizeDisplay = `${item.sizeText} / ${capText}`;
    } else {
      sizeDisplay = item.sizeText || capText || '容量未知';
    }
    subParts.push(sizeDisplay);
    const lockInfo = resolveVirtualDiskLockInfo(item, items);
    if (lockInfo.kind === 'missing') fileStatusText = '文件缺失';
    else if (lockInfo.kind === 'host-mounted') fileStatusText = '宿主机已挂载';
    else if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process') fileStatusText = '介质被占用';
    else if (lockInfo.kind === 'parent-in-use') fileStatusText = '子盘依赖中';
    if (fileStatusText) subParts.push(fileStatusText);
  }

  return {
    isDvd,
    isPhysical,
    isStale,
    isDifferencing,
    hasPath,
    isEmptyOptical,
    hasCaution: isStale || Boolean(fileStatusText),
    glyph,
    slotDisplay,
    slotDetailDisplay,
    sourceLabel,
    diskTypeLabel,
    sizeDisplay,
    serialText,
    parentPath,
    pathText,
    fileStatusText,
    subParts,
    subtitle: subParts.join(' ')
  };
}

function renderStorageIconBadgeHtml(meta, size = 38) {
  const fontSize = Math.max(15, Math.round(size * 0.45));
  const dimCls = meta.isEmptyOptical ? 'is-dimmed' : '';
  return `<div class="tc-head-icon-box ${dimCls}" style="width:${size}px;height:${size}px;font-size:${fontSize}px;"><span class="fi">${meta.glyph}</span></div>`;
}

function renderStorageDetailGridHtml(meta, renderTitleFirstKvItemHtml) {
  const safeKv = (opts) =>
    renderTitleFirstKvItemHtml({
      ...opts,
      stateText: escapeDeviceHtml(opts.stateText ?? ''),
      copyVal: opts.copyVal ? escapeDeviceHtml(opts.copyVal) : '',
      revealVal: opts.revealVal ? escapeDeviceHtml(opts.revealVal) : ''
    });

  const shortDefs = [
    { title: '存储来源', stateText: meta.sourceLabel, caution: meta.isStale },
    { title: '类型', stateText: meta.diskTypeLabel || (meta.isDvd ? (meta.isPhysical ? '物理光驱' : '虚拟光驱') : '虚拟磁盘') },
    { title: '插槽', stateText: meta.slotDetailDisplay }
  ];
  const pathDefs = [];

  if (meta.isPhysical) {
    shortDefs.push({ title: '序列号', stateText: meta.serialText || '--', copyVal: meta.serialText || '' });
    if (meta.pathText) {
      pathDefs.push({
        title: '介质路径',
        stateText: meta.pathText,
        copyVal: meta.isStale ? '' : meta.pathText,
        wide: true
      });
    }
  } else if (!meta.isEmptyOptical) {
    const extMatch = String(meta.pathText || '').match(/\.([a-z0-9]+)$/i);
    const formatText = extMatch ? extMatch[1].toUpperCase() : (meta.isDvd ? 'ISO' : 'VHDX');
    shortDefs.push({ title: '格式', stateText: formatText });
    if (meta.sizeDisplay) {
      const parts = String(meta.sizeDisplay).split(/\s*\/\s*/);
      shortDefs.push({ title: '文件大小', stateText: parts[0] || meta.sizeDisplay });
      if (!meta.isDvd && parts[1]) {
        shortDefs.push({ title: '虚拟容量', stateText: parts[1] });
      }
    }
    if (meta.isDifferencing && meta.parentPath) {
      pathDefs.push({ title: '父盘路径', stateText: meta.parentPath, copyVal: meta.parentPath, revealVal: meta.parentPath, wide: true });
    }
    if (meta.pathText) {
      pathDefs.push({
        title: '介质路径',
        stateText: meta.pathText,
        copyVal: meta.pathText,
        revealVal: meta.pathText,
        wide: true
      });
    }
  }

  const kvItems = [...shortDefs, ...pathDefs].map(safeKv);
  return `<div class="dt-kv-grid is-title-first is-2col">${kvItems.join('')}</div>`;
}

function renderStorageAddRowCardHtml(isEmpty = false) {
  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="stOpenAddBtn" type="button">
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">添加存储</div>
        </div>
      </div>
    </button>
  `;
}

function ensureStorageState(state, vm, initialItems) {
  if (!state.storageItemsByVm) state.storageItemsByVm = {};
  if (!state.storageItemsByVm[vm.id]) {
    if (vm.id === 'vm-test' && Array.isArray(state.storageItems)) {
      state.storageItemsByVm[vm.id] = state.storageItems;
    } else if (Array.isArray(vm.storageItems) && vm.storageItems.length > 0) {
      state.storageItemsByVm[vm.id] = JSON.parse(JSON.stringify(vm.storageItems));
    } else if (Array.isArray(vm.disks) && vm.disks.length > 0) {
      state.storageItemsByVm[vm.id] = vm.disks.map((d, i) => {
        const vhdMeta = normalizeVirtualDiskType(d);
        return {
          id: d.key || `st-${vm.id}-${i}`,
          driveType: d.driveType || 'HardDisk',
          diskType: d.diskType || 'Virtual',
          vhdType: vhdMeta.vhdType,
          vhdFormat: vhdMeta.label,
          displayName: d.title || formatStorageFileName(d.path, '虚拟磁盘.vhdx'),
          sizeText: d.fileSizeText || d.capacityText || '容量未知',
          capacityText: d.capacityText || '',
          parentPath: d.parentPath || '',
          basePath: d.basePath || '',
          diffDepth: d.diffDepth,
          controllerType: d.controllerType || 'SCSI',
          controllerNumber: d.controllerNumber ?? 0,
          controllerLocation: d.controllerLocation ?? i,
          path: d.path || '',
          hasIsoMedia: Boolean(d.hasIsoMedia),
          isPassthroughStale: false,
          shrinkFloorGb: d.shrinkFloorGb,
          partitionMode: d.partitionMode,
          lockState: d.lockState,
          lockDetail: d.lockDetail,
          expanded: false
        };
      });
    } else {
      state.storageItemsByVm[vm.id] = JSON.parse(JSON.stringify(initialItems || []));
    }
  }
  if (!state.storageMode) state.storageMode = 'list';
  if (!state.storageAddIntent) state.storageAddIntent = 'existing';
  if (!state.storageAddVariant) state.storageAddVariant = 'pivot-2x3';
  if (!state.storageForm) {
    state.storageForm = {
      driveType: 'HardDisk',
      sourceMode: 'existing',
      filePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      existingFilePath: 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
      newDiskPath: 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx',
      isoPath: '',
      vhdType: 'Dynamic',
      sizeGb: '128',
      sectorFormat: 'Default',
      blockSize: 'Default',
      parentPath: '',
      showAdvancedDiskOptions: false,
      isoSourceDir: 'C:\\Drivers\\Qualcomm_GPU',
      isoVolumeLabel: 'Qualcomm_GPU',
      isoOutputPath: 'D:\\Hyper-V\\ISO\\Qualcomm_GPU.iso',
      isoOutputCustom: false,
      physicalKind: 'disk',
      selectedPhysicalDiskNumber: 2,
      selectedPhysicalOpticalId: 'opt-0',
      autoLocation: true,
      controllerType: 'SCSI',
      controllerNumber: 0,
      location: 3
    };
  }
  if (state.storageForm.existingFilePath === undefined) {
    state.storageForm.existingFilePath = state.storageForm.filePath || 'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx';
  }
  if (state.storageForm.newDiskPath === undefined) {
    state.storageForm.newDiskPath = 'D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx';
  }
  if (!state.storageForm.sourceMode) {
    state.storageForm.sourceMode = deriveMatrixFromState(state, state.storageForm).sourceMode;
  }
  return state.storageItemsByVm[vm.id];
}

const ST_CAPACITY_STOPS = [16, 32, 40, 50, 64, 80, 100, 128, 160, 200, 256, 320, 512, 768, 1024, 1536, 2048, 4096];

const ST_SECTOR_STOPS = [
  { value: 'Default', label: '默认', tip: '默认' },
  { value: '512n', label: '512n', tip: '512n' },
  { value: '512e', label: '512e', tip: '512e' },
  { value: '4kn', label: '4Kn', tip: '4Kn' }
];

const ST_BLOCK_STOPS = [
  { value: 'Default', num: '默认', unit: '', tip: '默认' },
  { value: '1048576', num: '1', unit: 'MB', tip: '1 MB' },
  { value: '2097152', num: '2', unit: 'MB', tip: '2 MB' },
  { value: '4194304', num: '4', unit: 'MB', tip: '4 MB' },
  { value: '8388608', num: '8', unit: 'MB', tip: '8 MB' },
  { value: '16777216', num: '16', unit: 'MB', tip: '16 MB' },
  { value: '33554432', num: '32', unit: 'MB', tip: '32 MB' },
  { value: '67108864', num: '64', unit: 'MB', tip: '64 MB' },
  { value: '134217728', num: '128', unit: 'MB', tip: '128 MB' },
  { value: '268435456', num: '256', unit: 'MB', tip: '256 MB' }
];

function getStopIndex(stops, value) {
  const idx = stops.findIndex((s) => s.value === String(value || 'Default'));
  return idx >= 0 ? idx : 0;
}

function getSteppedStopPos(stops, rawVal) {
  const val = Number(rawVal);
  if (!Number.isFinite(val) || val <= stops[0]) return 0;
  const lastIdx = stops.length - 1;
  if (val >= stops[lastIdx]) return lastIdx;
  for (let i = 0; i < lastIdx; i += 1) {
    const a = stops[i];
    const b = stops[i + 1];
    if (val <= b) return i + (val - a) / Math.max(1, b - a);
  }
  return lastIdx;
}

function getCapacityStopPos(gb) {
  return getSteppedStopPos(ST_CAPACITY_STOPS, gb);
}

function formatCapacityEquiv(gb) {
  const val = Number(gb);
  if (!Number.isFinite(val) || val < 1024) return '';
  const tb = val / 1024;
  return `（${Number.isInteger(tb) ? tb : tb.toFixed(1).replace(/\.0$/, '')} TB）`;
}

export function syncVmDisksFromStorageState(state, vm) {
  if (!vm) return;
  const items = state.storageItemsByVm?.[vm.id];
  if (!Array.isArray(items)) return;
  const prevDisks = Array.isArray(vm.disks) ? vm.disks : [];
  vm.storageItems = items;
  vm.disks = storageItemsToVmDisks(items, prevDisks);
  vm.configText = formatVmSummaryConfigText(vm);
}

function renderEnergySliderTrackHtml({ id, min = 0, max, value, ratio, tooltipText, tooltipId = '', disabled = false }) {
  return `
    <div
      class="winui-energy-slider mode-fader thumb-slim-bar ${disabled ? 'is-disabled' : ''}"
      id="${id}"
      style="--energy-ratio:${Math.max(0, Math.min(1, ratio)).toFixed(4)};"
      role="slider"
      aria-valuemin="${min}"
      aria-valuemax="${max}"
      aria-valuenow="${value}"
      aria-disabled="${disabled}"
      tabindex="${disabled ? -1 : 0}"
    >
      <div class="winui-energy-tooltip" ${tooltipId ? `id="${tooltipId}"` : ''}>${escapeDeviceHtml(tooltipText)}</div>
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
}

function bindSteppedEnergySlider(slider, { count, onStep }) {
  if (!slider || count < 2) return;
  const thumbEl = slider.querySelector('.winui-energy-thumb');
  const maxIdx = count - 1;
  let dragging = false;
  let grabOffsetPx = 0;

  const commitIdx = (idx) => {
    const clamped = Math.max(0, Math.min(maxIdx, idx));
    slider.style.setProperty('--energy-ratio', (clamped / maxIdx).toFixed(4));
    slider.setAttribute('aria-valuenow', String(clamped));
    onStep?.(clamped);
  };

  const updateFromClientX = (clientX) => {
    const rect = slider.getBoundingClientRect();
    const thumbW = thumbEl ? thumbEl.offsetWidth : 14;
    const usableW = Math.max(1, rect.width - thumbW);
    const x = clientX - rect.left - grabOffsetPx;
    const r = Math.max(0, Math.min(1, x / usableW));
    commitIdx(Math.round(r * maxIdx));
  };

  slider.addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || slider.classList.contains('is-disabled')) return;
    e.preventDefault();
    dragging = true;
    slider.classList.add('is-dragging');
    const thumbRect = thumbEl?.getBoundingClientRect();
    if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
      grabOffsetPx = e.clientX - thumbRect.left;
    } else {
      grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 14) / 2;
      updateFromClientX(e.clientX);
    }
    slider.setPointerCapture(e.pointerId);
  });

  slider.addEventListener('pointermove', (e) => {
    if (!dragging) return;
    updateFromClientX(e.clientX);
  });

  const endDrag = (e) => {
    if (!dragging) return;
    dragging = false;
    slider.classList.remove('is-dragging');
    try {
      slider.releasePointerCapture(e.pointerId);
    } catch {}
  };

  slider.addEventListener('pointerup', endDrag);
  slider.addEventListener('pointercancel', endDrag);

  slider.addEventListener('keydown', (e) => {
    if (slider.classList.contains('is-disabled')) return;
    const cur = Math.round(Number(slider.getAttribute('aria-valuenow')) || 0);
    if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') {
      e.preventDefault();
      commitIdx(cur - 1);
    } else if (e.key === 'ArrowRight' || e.key === 'ArrowUp') {
      e.preventDefault();
      commitIdx(cur + 1);
    }
  });
}

const ST_PARENT_DISK_SCENARIOS = [
  { key: 'idmismatch', label: '父盘 ID 不一致', path: 'D:\\Hyper-V\\Base\\Win11_24H2_Base_Copy.vhdx' },
  { key: 'valid', label: '有效 VHDX', path: 'D:\\Hyper-V\\Virtual Hard Disks\\base_win11.vhdx' },
  { key: 'chain2', label: '二级差异链', path: 'D:\\Hyper-V\\Virtual Hard Disks\\child_stage.vhdx' },
  { key: 'chain4', label: '四级差异链', path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage4.vhdx' },
  { key: 'mismatch', label: '格式冲突', path: 'D:\\Hyper-V\\Base\\Legacy_System.vhd' },
  { key: 'locked', label: '占用中', path: 'D:\\Hyper-V\\VMs\\win11_running\\os.vhdx' },
  { key: 'broken', label: '上游断链', path: 'D:\\Hyper-V\\VMs\\broken_diff.vhdx' }
];

const ST_PARENT_BADGE_GLYPHS = {
  success: '<span class="fi" aria-hidden="true">&#xE73E;</span>',
  warning: '<span class="fi" aria-hidden="true">&#xF13C;</span>',
  error: '<span class="fi" aria-hidden="true">&#xE711;</span>',
  info: '<span class="fi" aria-hidden="true">&#xE946;</span>'
};

function inspectParentDiskState(f, opts = {}) {
  const mode = opts.mode === 'edit' ? 'edit' : 'create';
  const raw = String(f?.parentPath || '').trim();
  if (!raw) {
    return { severity: 'info', title: '未选择父盘', chain: null, fixExt: '' };
  }

  const lower = raw.toLowerCase();
  const targetPath =
    mode === 'edit' ? String(opts.targetPath || f?.newDiskPath || '').trim() : getStorageAddNewDiskPath(f).trim();
  const targetExt = targetPath.toLowerCase().endsWith('.vhd') ? '.vhd' : targetPath.toLowerCase().endsWith('.vhdx') ? '.vhdx' : '';
  const hasDiskExt = lower.endsWith('.vhdx') || lower.endsWith('.vhd');

  if (!hasDiskExt) {
    const hasOtherExt = /\.[a-z0-9]{1,8}$/i.test(raw);
    return hasOtherExt
      ? { severity: 'error', title: '仅支持 .vhd / .vhdx 文件', chain: null, fixExt: '' }
      : { severity: 'info', title: '输入 .vhd 或 .vhdx 文件路径', chain: null, fixExt: '' };
  }

  if (mode === 'edit' && targetPath && lower === targetPath.toLowerCase()) {
    return { severity: 'error', title: '父盘路径不能指向当前磁盘自身', chain: null, fixExt: '' };
  }

  const targetName = formatStorageFileName(targetPath, 'new_disk.vhdx');
  const targetNode = { name: targetName, path: targetPath || targetName };
  const fileName = formatStorageFileName(raw, 'parent.vhdx');
  const parentNode = { name: fileName, path: raw };

  if (lower.includes('broken') || lower.includes('missing')) {
    return {
      severity: 'error',
      title: '上游父盘缺失',
      chain: [
        targetNode,
        parentNode,
        { name: 'missing_base.vhdx', path: 'D:\\Hyper-V\\Base\\missing_base.vhdx', missing: true }
      ],
      fixExt: ''
    };
  }

  const parentIsVhd = lower.endsWith('.vhd');
  const parentExt = parentIsVhd ? '.vhd' : '.vhdx';
  const parentFormat = parentIsVhd ? 'VHD' : 'VHDX';

  if (lower.includes('running') || lower.includes('locked')) {
    return {
      severity: 'warning',
      title: '父盘文件正被占用',
      chain: [targetNode, parentNode],
      fixExt: mode === 'create' && targetExt && targetExt !== parentExt ? parentExt : ''
    };
  }

  const isChain4 = lower.includes('stage4') || (lower.includes('4') && lower.includes('stage'));
  const isChain3 = !isChain4 && lower.includes('win11_24h2_base');
  const isChain2 = !isChain4 && !isChain3 && (lower.includes('child') || lower.includes('diff'));
  const chainNodes = isChain4
    ? [
        targetNode,
        parentNode,
        { name: 'stage3.vhdx', path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage3.vhdx' },
        { name: 'stage2.vhdx', path: 'D:\\Hyper-V\\Virtual Hard Disks\\stage2.vhdx' },
        { name: 'base_win11.vhdx', path: 'D:\\Hyper-V\\Base\\base_win11.vhdx' }
      ]
    : isChain3
      ? [
          targetNode,
          parentNode,
          { name: 'Win11_24H2_Sysprep.vhdx', path: 'D:\\Hyper-V\\Base\\Win11_24H2_Sysprep.vhdx' },
          { name: 'Win11_24H2_Golden.vhdx', path: 'D:\\Hyper-V\\Base\\Win11_24H2_Golden.vhdx' }
        ]
      : isChain2
        ? [
            targetNode,
            parentNode,
            { name: 'base_win11.vhdx', path: 'D:\\Hyper-V\\Base\\base_win11.vhdx' }
          ]
        : [targetNode, parentNode];

  if (targetExt && targetExt !== parentExt) {
    if (mode === 'edit') {
      return {
        severity: 'error',
        title: `父盘格式 ${parentFormat} 与当前磁盘不一致`,
        chain: chainNodes,
        fixExt: ''
      };
    }
    return {
      severity: 'warning',
      title: `保存后缀与父盘 ${parentFormat} 不一致`,
      chain: chainNodes,
      fixExt: parentExt
    };
  }

  const linkedLower = String(opts.linkedParentPath || '').trim().toLowerCase();
  const isIdMismatch = mode === 'edit' && /(?:copy|clone|rebuilt|id[-_]?mismatch)/i.test(raw) && lower !== linkedLower;
  if (isIdMismatch) {
    return {
      severity: 'warning',
      title: f?.ignoreParentId ? '已允许忽略 ID 强制连接' : '父盘 ID 不一致',
      chain: chainNodes,
      fixExt: '',
      idMismatch: true,
      forceAllowed: Boolean(f?.ignoreParentId)
    };
  }

  return {
    severity: 'success',
    title: '已连接到父盘',
    chain: chainNodes,
    fixExt: '',
    idMismatch: false,
    forceAllowed: false
  };
}

function renderInlineChainHtml(chain) {
  if (!Array.isArray(chain) || chain.length < 2) return { html: '', title: '' };
  const fullChainTitle = chain.map((n) => (n.missing ? `${n.path} (缺失)` : n.path)).join(' → ');
  const visible =
    chain.length > 3
      ? [chain[0], chain[1], { name: '…' }, chain[chain.length - 1]]
      : chain;
  const parts = visible.map((node) => {
    if (node.missing) {
      return `<span class="st-pinspect-missing">${escapeDeviceHtml(`${node.name} (缺失)`)}</span>`;
    }
    return escapeDeviceHtml(node.name);
  });
  return {
    html: `<span class="st-pinspect-chain">${parts.join(' &#x2192; ')}</span>`,
    title: fullChainTitle
  };
}

function renderStorageInlineBannerHtml({ severity = 'info', text, title = '', actionHtml = '' }) {
  const sevCls = severity === 'error' ? '' : `is-${severity}`;
  const badgeGlyph = ST_PARENT_BADGE_GLYPHS[severity] || ST_PARENT_BADGE_GLYPHS.info;
  return `
    <div class="winui-floating-banner is-inline ${sevCls}" role="status">
      <span class="winui-floating-banner-badge">${badgeGlyph}</span>
      <div class="st-pinspect-line" title="${escapeDeviceHtml(title || text)}">
        <span class="st-pinspect-title">${escapeDeviceHtml(text)}</span>
      </div>
      ${actionHtml}
    </div>
  `;
}

function inspectExistingPathState(f, effectiveDriveType) {
  const isDisk = effectiveDriveType === 'HardDisk';
  const raw = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
  if (!raw) return null;
  if (isDisk ? /\.vhdx?$/i.test(raw) : /\.iso$/i.test(raw)) return null;
  const hasDotExt = /\.[a-z0-9]{1,8}$/i.test(raw);
  return hasDotExt
    ? { severity: 'error', text: isDisk ? '仅支持 .vhd / .vhdx 文件' : '仅支持 .iso 映像文件' }
    : { severity: 'info', text: isDisk ? '输入 .vhd 或 .vhdx 文件路径' : '输入 .iso 文件路径' };
}

function inspectNewDiskPathState(f) {
  const raw = getStorageAddNewDiskPath(f).trim();
  if (!raw || /\.vhdx?$/i.test(raw)) return null;
  const hasDotExt = /\.[a-z0-9]{1,8}$/i.test(raw);
  return hasDotExt
    ? { severity: 'error', text: '虚拟磁盘仅支持 .vhd / .vhdx 后缀' }
    : { severity: 'info', text: '文件名请以 .vhd 或 .vhdx 结尾' };
}

function inspectNewDiskCapState(f) {
  if ((f.vhdType || 'Dynamic') === 'Differencing') return null;
  const path = getStorageAddNewDiskPath(f).trim();
  const isVhd = /\.vhd$/i.test(path);
  const sizeVal = Number.parseInt(String(f.sizeGb ?? ''), 10);
  if (isVhd && Number.isFinite(sizeVal) && sizeVal > 2040) {
    return { severity: 'warning', text: '.vhd 格式上限为 2040 GB', fixVhdx: true };
  }
  return null;
}

function inspectNewIsoOutputState(f) {
  const raw = String(f.isoOutputPath || '').trim();
  if (!raw || /\.iso$/i.test(raw)) return null;
  const hasDotExt = /\.[a-z0-9]{1,8}$/i.test(raw);
  return hasDotExt
    ? { severity: 'error', text: 'ISO 文件路径仅支持 .iso 后缀' }
    : { severity: 'info', text: '文件名请以 .iso 结尾' };
}

function renderParentInspectHtml(f, opts = {}) {
  const insp = inspectParentDiskState(f, opts);
  const sevCls = insp.severity === 'error' ? '' : `is-${insp.severity}`;
  const badgeGlyph = ST_PARENT_BADGE_GLYPHS[insp.severity] || ST_PARENT_BADGE_GLYPHS.info;
  const inlineChain = renderInlineChainHtml(insp.chain);
  const forceBtnHtml = insp.idMismatch
    ? insp.forceAllowed
      ? '<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-force-connect="false">取消强制</button>'
      : '<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-force-connect="true" title="若确认父盘内容完全一致，可跳过 ID 校验直接连接">强制连接</button>'
    : '';
  const fixBtnHtml = insp.fixExt
    ? `<button class="winui-btn st-pinspect-fix-btn" type="button" data-st-parent-fix-ext="${insp.fixExt}">改为 ${insp.fixExt}</button>`
    : forceBtnHtml;

  return `
    <div class="winui-floating-banner is-inline ${sevCls}" role="status">
      <span class="winui-floating-banner-badge">${badgeGlyph}</span>
      <div class="st-pinspect-line" title="${escapeDeviceHtml(inlineChain.title || insp.title)}">
        <span class="st-pinspect-title">${escapeDeviceHtml(insp.title)}</span>
        ${inlineChain.html}
      </div>
      ${fixBtnHtml}
    </div>
  `;
}

function deriveMatrixFromState(state, f) {
  const intent = state.storageAddIntent || 'existing';
  if (intent === 'new-disk') return { driveType: 'HardDisk', sourceMode: 'create' };
  if (intent === 'new-iso') return { driveType: 'DvdDrive', sourceMode: 'create' };
  if (intent === 'physical') {
    return { driveType: f.physicalKind === 'optical' ? 'DvdDrive' : 'HardDisk', sourceMode: 'physical' };
  }
  return { driveType: f.driveType === 'DvdDrive' ? 'DvdDrive' : 'HardDisk', sourceMode: 'existing' };
}

function applyMatrixSelection(state, f, driveType, sourceMode) {
  const nextDrive = driveType === 'DvdDrive' ? 'DvdDrive' : 'HardDisk';
  const nextSource = sourceMode === 'create' || sourceMode === 'physical' ? sourceMode : 'existing';
  f.driveType = nextDrive;
  f.sourceMode = nextSource;
  if (nextSource === 'existing') {
    state.storageAddIntent = 'existing';
  } else if (nextSource === 'create') {
    state.storageAddIntent = nextDrive === 'DvdDrive' ? 'new-iso' : 'new-disk';
  } else {
    state.storageAddIntent = 'physical';
    f.physicalKind = nextDrive === 'DvdDrive' ? 'optical' : 'disk';
  }
}

function getStorageAddExistingDiskPath(f) {
  return String(f.existingFilePath ?? f.filePath ?? '');
}

function getStorageAddNewDiskPath(f) {
  const fallbackDir = String(f?.defaultVhdDir || 'D:\\Hyper-V\\Virtual Hard Disks').replace(/[\\/]+$/, '');
  return String(f.newDiskPath ?? `${fallbackDir}\\new_disk.vhdx`);
}

function syncIsoOutputFromVolume(f) {
  if (f.isoOutputCustom) return false;
  const vol = String(f.isoVolumeLabel || 'NewISO').trim() || 'NewISO';
  const safeVol = vol.replace(/[\\/:*?"<>|]/g, '_');
  const fallbackDir = String(f?.defaultVhdDir || 'D:\\Hyper-V\\ISO').replace(/[\\/]+$/, '');
  f.isoOutputPath = `${fallbackDir}\\${safeVol}.iso`;
  return true;
}

function resolvePhysicalSelection(HOST_PHYSICAL_DISKS, items, f) {
  const attachedDiskNums = new Set(
    items.filter((x) => x.diskType === 'Physical' && Number.isFinite(Number(x.diskNumber))).map((x) => Number(x.diskNumber))
  );
  const selectableDisks = HOST_PHYSICAL_DISKS.filter((d) => d.canPassthrough && !attachedDiskNums.has(d.number));
  const selectableSet = new Set(selectableDisks.map((d) => d.number));
  if (!Array.isArray(f.selectedPhysicalDiskNumbers)) {
    const legacyNum = Number(f.selectedPhysicalDiskNumber);
    if (Number.isFinite(legacyNum) && selectableSet.has(legacyNum)) {
      f.selectedPhysicalDiskNumbers = [legacyNum];
    } else {
      f.selectedPhysicalDiskNumbers = selectableDisks[0] ? [selectableDisks[0].number] : [];
    }
  } else {
    f.selectedPhysicalDiskNumbers = f.selectedPhysicalDiskNumbers.map(Number).filter((n) => selectableSet.has(n));
  }
  const activeDiskNum = f.selectedPhysicalDiskNumbers[0] ?? null;
  f.selectedPhysicalDiskNumber = activeDiskNum;
  return {
    attachedDiskNums,
    selectableDisks,
    selectedNumbers: f.selectedPhysicalDiskNumbers,
    selectedSet: new Set(f.selectedPhysicalDiskNumbers),
    activeDiskNum
  };
}

function resolvePhysicalOpticalSelection(HOST_OPTICAL_DRIVES, items, f) {
  const attachedOpticalIds = new Set(
    items.filter((x) => x.diskType === 'Physical' && x.driveType === 'DvdDrive').map((x) => String(x.pnpDeviceId || x.displayName || '').trim())
  );
  const isOpticalAttached = (o) =>
    attachedOpticalIds.has(String(o.pnpDeviceId || '').trim()) || attachedOpticalIds.has(String(o.model || '').trim());
  const selectableOpticals = HOST_OPTICAL_DRIVES.filter((o) => o.canPassthrough !== false && !isOpticalAttached(o));
  const selectableSet = new Set(selectableOpticals.map((o) => o.id));
  if (!Array.isArray(f.selectedPhysicalOpticalIds)) {
    const legacyId = String(f.selectedPhysicalOpticalId || '');
    if (legacyId && selectableSet.has(legacyId)) {
      f.selectedPhysicalOpticalIds = [legacyId];
    } else {
      f.selectedPhysicalOpticalIds = selectableOpticals[0] ? [selectableOpticals[0].id] : [];
    }
  } else {
    f.selectedPhysicalOpticalIds = f.selectedPhysicalOpticalIds.filter((id) => selectableSet.has(id));
  }
  f.selectedPhysicalOpticalId = f.selectedPhysicalOpticalIds[0] ?? null;
  return {
    isOpticalAttached,
    selectableOpticals,
    selectedIds: f.selectedPhysicalOpticalIds,
    selectedSet: new Set(f.selectedPhysicalOpticalIds)
  };
}

function isAddStorageConfirmDisabled({ intent, effectiveDriveType, generation, running, f, activeSlot }) {
  if (generation === 1 && running && effectiveDriveType === 'DvdDrive') return true;
  if (!activeSlot) return true;
  if (intent === 'existing') {
    const isDisk = effectiveDriveType === 'HardDisk';
    const raw = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
    if (isDisk) return !/\.vhdx?$/i.test(raw);
    return Boolean(raw) && !/\.iso$/i.test(raw);
  }
  if (intent === 'new-disk') {
    if (!/\.vhdx?$/i.test(getStorageAddNewDiskPath(f).trim())) return true;
    if (f.vhdType === 'Differencing') return inspectParentDiskState(f).severity !== 'success';
    const sizeVal = Number.parseInt(String(f.sizeGb || ''), 10);
    if (!(Number.isFinite(sizeVal) && sizeVal >= 1)) return true;
    return Boolean(inspectNewDiskCapState(f));
  }
  if (intent === 'new-iso') {
    const srcOk = Boolean(String(f.isoSourceDir || '').trim());
    const outOk = /\.iso$/i.test(String(f.isoOutputPath || '').trim());
    return !srcOk || !outOk;
  }
  if (intent === 'physical') {
    if (f.physicalKind === 'optical') {
      return generation !== 1 || !Array.isArray(f.selectedPhysicalOpticalIds) || f.selectedPhysicalOpticalIds.length === 0;
    }
    return !Array.isArray(f.selectedPhysicalDiskNumbers) || f.selectedPhysicalDiskNumbers.length === 0;
  }
  return false;
}

function renderMatrixDriveRowHtml({ matrixDrive, matrixSource, generation }) {
  const desc =
    matrixSource === 'existing'
      ? matrixDrive === 'HardDisk'
        ? '连接已存在的 .vhd / .vhdx 虚拟硬盘'
        : '挂载 .iso 映像文件，或留空添加空白光驱'
      : matrixSource === 'create'
        ? matrixDrive === 'HardDisk'
          ? '创建空白动态扩展、固定大小或差异虚拟硬盘'
          : '将宿主机文件夹内容打包制作成 .iso 映像'
        : matrixDrive === 'HardDisk'
          ? '直通宿主机物理硬盘（联机磁盘将自动脱机）'
          : generation === 1
            ? '直接直通宿主机物理光驱硬件（IDE）'
            : '仅第 1 代 IDE 支持物理光驱，第 2 代请用 ISO 映像';

  const dvdMuted = matrixSource === 'physical' && generation !== 1 ? 'is-muted' : '';
  return `
    <div class="winui-card-row">
      <div>
        <div class="setting-row-title">设备类型</div>
        <div class="winui-row-desc">${escapeDeviceHtml(desc)}</div>
      </div>
      <div class="isa-pill-track inline-width" role="tablist">
        <button class="isa-pill-btn ${matrixDrive === 'HardDisk' ? 'active' : ''}" data-st-matrix-drive="HardDisk" type="button">硬盘</button>
        <button class="isa-pill-btn ${matrixDrive === 'DvdDrive' ? 'active' : ''} ${dvdMuted}" data-st-matrix-drive="DvdDrive" type="button">光驱</button>
      </div>
    </div>
  `;
}

function renderMatrixSourceRowHtml({ matrixDrive, matrixSource, generation }) {
  const isDvd = matrixDrive === 'DvdDrive';
  const labels = isDvd
    ? { existing: '连接文件', create: '新建 ISO', physical: '物理光驱' }
    : { existing: '连接文件', create: '新建硬盘', physical: '物理磁盘' };
  const physDisabled = isDvd && generation !== 1;
  const physMuted = physDisabled ? 'is-muted' : '';

  return `
    <div class="winui-card-row">
      <div class="setting-row-title">添加方式</div>
      <div class="isa-pill-track cols-3 st-source-track" role="tablist">
        <button class="isa-pill-btn ${matrixSource === 'existing' ? 'active' : ''}" data-st-matrix-source="existing" type="button">${labels.existing}</button>
        <button class="isa-pill-btn ${matrixSource === 'create' ? 'active' : ''}" data-st-matrix-source="create" type="button">${labels.create}</button>
        <button class="isa-pill-btn ${matrixSource === 'physical' ? 'active' : ''} ${physMuted}" data-st-matrix-source="physical" type="button" ${physDisabled ? 'disabled title="仅第 1 代虚拟机支持直通物理光驱"' : ''}>${labels.physical}</button>
      </div>
    </div>
  `;
}

function renderStorageAddBodyRowsHtml({ f, intent, effectiveDriveType, generation, items, HOST_PHYSICAL_DISKS, HOST_OPTICAL_DRIVES, headerRowsHtml, renderSettingLabelHtml }) {
  if (intent === 'existing') {
    const isDisk = effectiveDriveType === 'HardDisk';
    const activePath = isDisk ? getStorageAddExistingDiskPath(f) : String(f.isoPath || '');
    const pathState = inspectExistingPathState(f, effectiveDriveType);
    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">${isDisk ? '虚拟磁盘文件路径' : 'ISO 映像文件'}</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stExistingPathInput" value="${escapeDeviceHtml(activePath)}" placeholder="${isDisk ? 'D:\\Hyper-V\\Virtual Hard Disks\\disk.vhdx' : 'D:\\ISO\\system.iso（可留空以添加空光驱）'}" />
            <button class="winui-btn" id="stExistingBrowseBtn" type="button">浏览</button>
          </div>
          <div id="stExistingInspectHost">${pathState ? renderStorageInlineBannerHtml(pathState) : ''}</div>
        </div>
      </div>
    `;
  }

  if (intent === 'new-disk') {
    const vhdType = f.vhdType || 'Dynamic';
    const isDiff = vhdType === 'Differencing';
    const curSizeRaw = String(f.sizeGb ?? '128').trim();
    const curSizeNum = Math.max(1, Number.parseInt(curSizeRaw, 10) || 128);
    const capPos = getCapacityStopPos(curSizeNum);
    const capRatio = capPos / Math.max(1, ST_CAPACITY_STOPS.length - 1);
    const capEquiv = formatCapacityEquiv(curSizeNum);
    const sectorIdx = getStopIndex(ST_SECTOR_STOPS, f.sectorFormat);
    const sectorStop = ST_SECTOR_STOPS[sectorIdx];
    const blockIdx = getStopIndex(ST_BLOCK_STOPS, f.blockSize);
    const blockStop = ST_BLOCK_STOPS[blockIdx];
    const advOpen = Boolean(f.showAdvancedDiskOptions);
    const savePathState = inspectNewDiskPathState(f);
    const capNoticeState = inspectNewDiskCapState(f);
    const capNoticeHtml = capNoticeState
      ? renderStorageInlineBannerHtml({
          severity: capNoticeState.severity,
          text: capNoticeState.text,
          actionHtml: capNoticeState.fixVhdx
            ? '<button class="winui-btn st-pinspect-fix-btn" type="button" id="stCapFixVhdxBtn">改存 .vhdx</button>'
            : ''
        })
      : '';
    const diskTypeDesc =
      '动态扩展：按写入块动态分配宿主机空间。\n' +
      '固定大小：创建时按逻辑容量一次性预分配全部空间。\n' +
      '差异磁盘：链接只读父盘，仅记录增量写入块。';

    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">虚拟磁盘文件路径</span>
            <span class="st-field-hint">按文件扩展名区分 .vhd / .vhdx</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stNewDiskPathInput" value="${escapeDeviceHtml(getStorageAddNewDiskPath(f))}" placeholder="D:\\Hyper-V\\Virtual Hard Disks\\new_disk.vhdx" />
            <button class="winui-btn" id="stNewDiskBrowseBtn" type="button">保存到</button>
          </div>
          <div id="stNewDiskPathInspectHost">${savePathState ? renderStorageInlineBannerHtml(savePathState) : ''}</div>
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml('磁盘类型', diskTypeDesc)}
          <div class="isa-pill-track cols-3 inline-width" role="tablist">
            <button class="isa-pill-btn ${vhdType === 'Dynamic' ? 'active' : ''}" data-st-vhdtype="Dynamic" type="button">动态扩展</button>
            <button class="isa-pill-btn ${vhdType === 'Fixed' ? 'active' : ''}" data-st-vhdtype="Fixed" type="button">固定大小</button>
            <button class="isa-pill-btn ${vhdType === 'Differencing' ? 'active' : ''}" data-st-vhdtype="Differencing" type="button">差异磁盘</button>
          </div>
        </div>
        ${
          isDiff
            ? `
              <div class="st-field-stack">
                <div class="st-field-head">
                  <span class="st-field-title">父盘路径</span>
                  <span class="st-field-hint">容量与扇区格式自动继承父盘</span>
                </div>
                <div class="st-input-group">
                  <input type="text" class="winui-textbox is-mono" id="stParentDiskInput" value="${escapeDeviceHtml(f.parentPath || '')}" placeholder="选择只读父盘文件 (.vhd / .vhdx)" />
                  <button class="winui-btn" id="stParentBrowseBtn" type="button">浏览</button>
                </div>
                <div id="stParentInspectHost">${renderParentInspectHtml(f)}</div>
              </div>
            `
            : `
              <div class="st-slider-block">
                <div class="energy-card-head">
                  ${renderSettingLabelHtml('虚拟容量', '暴露给虚拟机的逻辑容量（GiB），.vhd 上限 2040 GiB，.vhdx 上限 64 TiB。')}
                  <div class="energy-val-inline">
                    <input
                      type="text"
                      class="energy-num-input compact-num"
                      id="stNewDiskSizeInput"
                      value="${escapeDeviceHtml(curSizeRaw)}"
                      style="width:${Math.max(2, curSizeRaw.length + 0.5)}ch;"
                    />
                    <span class="energy-num-unit">GiB</span>
                  </div>
                </div>
                ${renderEnergySliderTrackHtml({
                  id: 'stCapacitySlider',
                  max: ST_CAPACITY_STOPS.length - 1,
                  value: Math.round(capPos),
                  ratio: capRatio,
                  tooltipText: `${curSizeNum} GiB${capEquiv}`,
                  tooltipId: 'stCapacityTooltip'
                })}
                <div id="stNewDiskCapInspectHost">${capNoticeHtml}</div>
              </div>
              <div class="winui-card-row" id="stAdvancedToggleRow" style="cursor:pointer;">
                <div class="setting-row-title">高级格式参数</div>
                <span class="fi" style="font-size:12px;color:var(--TextFillColorSecondaryBrush);">${advOpen ? '&#xE70E;' : '&#xE70D;'}</span>
              </div>
              ${
                advOpen
                  ? `
                    <div class="st-adv-slider-grid">
                      <div class="st-adv-slider-col">
                        <div class="energy-card-head">
                          ${renderSettingLabelHtml(
                            '物理扇区格式',
                            '逻辑扇区为来宾寻址单位，物理扇区为底层写入对齐单位：\n默认：不指定扇区参数，采用创建器默认配置。\n512n：逻辑 512 B / 物理 512 B\n512e：逻辑 512 B / 物理 4096 B\n4Kn：逻辑 4096 B / 物理 4096 B'
                          )}
                          <div class="energy-val-inline">
                            <span class="energy-num-input compact-num is-readonly" id="stSectorValText">${escapeDeviceHtml(sectorStop.label)}</span>
                          </div>
                        </div>
                        ${renderEnergySliderTrackHtml({
                          id: 'stSectorSlider',
                          max: ST_SECTOR_STOPS.length - 1,
                          value: sectorIdx,
                          ratio: sectorIdx / Math.max(1, ST_SECTOR_STOPS.length - 1),
                          tooltipText: sectorStop.tip,
                          tooltipId: 'stSectorTooltip'
                        })}
                      </div>
                      <div class="st-adv-slider-col">
                        <div class="energy-card-head">
                          ${renderSettingLabelHtml(
                            '虚拟块大小',
                            '.vhdx 块分配表（BAT）单个有效载荷块大小：\n默认：不指定块大小参数，采用创建器默认配置。\n块越小，稀疏分配粒度越细。块越大，元数据开销越低。'
                          )}
                          <div class="energy-val-inline">
                            <span class="energy-num-input compact-num is-readonly" id="stBlockNumText">${escapeDeviceHtml(blockStop.num)}</span>
                            <span class="energy-num-unit" id="stBlockUnitText" style="${blockStop.unit ? '' : 'display:none;'}">${escapeDeviceHtml(blockStop.unit)}</span>
                          </div>
                        </div>
                        ${renderEnergySliderTrackHtml({
                          id: 'stBlockSlider',
                          max: ST_BLOCK_STOPS.length - 1,
                          value: blockIdx,
                          ratio: blockIdx / Math.max(1, ST_BLOCK_STOPS.length - 1),
                          tooltipText: blockStop.tip,
                          tooltipId: 'stBlockTooltip'
                        })}
                      </div>
                    </div>
                  `
                  : ''
              }
            `
        }
      </div>
    `;
  }

  if (intent === 'new-iso') {
    const isoOutState = inspectNewIsoOutputState(f);
    return `
      <div class="winui-card" style="margin-bottom:0;">
        ${headerRowsHtml}
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">来源目录</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stIsoSourceInput" value="${escapeDeviceHtml(f.isoSourceDir || '')}" placeholder="C:\\Drivers\\Package" />
            <button class="winui-btn" id="stIsoFolderBrowseBtn" type="button">浏览</button>
          </div>
        </div>
        <div class="winui-card-row">
          <div class="setting-row-title">卷标</div>
          <input type="text" class="winui-textbox" id="stIsoVolumeInput" style="width:240px;" value="${escapeDeviceHtml(f.isoVolumeLabel || '')}" placeholder="NewISO" />
        </div>
        <div class="st-field-stack">
          <div class="st-field-head">
            <span class="st-field-title">输出路径</span>
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stIsoOutputInput" value="${escapeDeviceHtml(f.isoOutputPath || '')}" placeholder="D:\\Hyper-V\\ISO\\output.iso" />
            <button class="winui-btn" id="stIsoOutputBrowseBtn" type="button">保存到</button>
          </div>
          <div id="stNewIsoInspectHost">${isoOutState ? renderStorageInlineBannerHtml(isoOutState) : ''}</div>
        </div>
      </div>
    `;
  }

  // intent === 'physical'
  const { attachedDiskNums, selectedSet: selectedDiskSet } = resolvePhysicalSelection(HOST_PHYSICAL_DISKS, items, f);
  const showOptical = f.physicalKind === 'optical';
  const { isOpticalAttached, selectedSet: selectedOpticalSet } = resolvePhysicalOpticalSelection(HOST_OPTICAL_DRIVES, items, f);

  const sortedPhysicalDisks = sortPickerByAvailability(HOST_PHYSICAL_DISKS, (d) => {
    if (d.canPassthrough && !attachedDiskNums.has(d.number)) return 0;
    return attachedDiskNums.has(d.number) ? 1 : 2;
  });

  const diskPickerHtml =
    sortedPhysicalDisks.length === 0
      ? `
        <div class="winui-floating-banner is-inline is-info" role="status">
          <span class="winui-floating-banner-badge">${ST_PARENT_BADGE_GLYPHS.info}</span>
          <div class="st-pinspect-line">
            <span class="st-pinspect-title">未检测到宿主机物理磁盘</span>
          </div>
        </div>
      `
      : sortedPhysicalDisks.map((d) => {
          const alreadyAdded = attachedDiskNums.has(d.number);
          const disabled = !d.canPassthrough || alreadyAdded;
          const sel = !disabled && selectedDiskSet.has(d.number);
          const isOnline = String(d.status || '').toLowerCase() === 'online';
          const statusText = isOnline ? '联机' : String(d.status || '').toLowerCase() === 'offline' ? '脱机' : d.status;
          const reasonText = d.unavailabilityReason || '当前不可作为直通磁盘';
          const tagHtml = alreadyAdded
            ? '<span class="dev-picker-tag">已添加</span>'
            : !d.canPassthrough
              ? `<span class="dev-picker-tag-wrap"><span class="dev-picker-tag">不可直通</span><button class="setting-info-btn" style="width:18px;height:18px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:14px;">&#xE946;</span></button></span>`
              : '<span class="dev-picker-tag">可直通</span>';
          const tagName = disabled ? 'div' : 'button';
          return `
            <${tagName}
              class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
              ${disabled ? '' : `data-phys-disk="${d.number}" type="button"`}
            >
              <span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>
              <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;"><span class="fi">&#xEC59;</span></div>
              <div style="min-width:0;">
                <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(d.friendlyName)}</div>
                <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                  <span class="dev-b-sub-part">${escapeDeviceHtml(`磁盘 ${d.number}`)}</span><span class="dev-b-sub-part">${escapeDeviceHtml(d.busType)}</span><span class="dev-b-sub-part">${escapeDeviceHtml(statusText)}</span>
                </div>
              </div>
              <div class="dev-picker-meta-right">
                ${tagHtml}
                <span class="dev-status-muted">${escapeDeviceHtml(d.sizeText)}</span>
              </div>
            </${tagName}>
          `;
        }).join('');

  const opticalPickerHtml =
    generation !== 1
      ? `
        <div class="winui-floating-banner is-inline is-warning" role="status">
          <span class="winui-floating-banner-badge">${ST_PARENT_BADGE_GLYPHS.warning}</span>
          <div class="st-pinspect-line">
            <span class="st-pinspect-title">第 2 代虚拟机不支持物理光驱直通（仅第 1 代 IDE 支持）</span>
          </div>
          <button class="winui-btn st-pinspect-fix-btn" id="stSwitchToVirtualDvdBtn" type="button">改用连接文件</button>
        </div>
      `
      : HOST_OPTICAL_DRIVES.length === 0
        ? `
          <div class="winui-floating-banner is-inline is-info" role="status">
            <span class="winui-floating-banner-badge">${ST_PARENT_BADGE_GLYPHS.info}</span>
            <div class="st-pinspect-line">
              <span class="st-pinspect-title">未检测到宿主机物理光驱</span>
            </div>
          </div>
        `
        : sortPickerByAvailability(HOST_OPTICAL_DRIVES, (o) => {
            const added = isOpticalAttached(o);
            const canPass = o.canPassthrough !== false;
            if (!added && canPass) return 0;
            return added ? 1 : 2;
          }).map((o, idx) => {
            const alreadyAdded = isOpticalAttached(o);
            const canPass = o.canPassthrough !== false;
            const disabled = !canPass || alreadyAdded;
            const sel = !disabled && selectedOpticalSet.has(o.id);
            const reasonText = o.unavailabilityReason || '当前不可作为直通光驱';
            const tagHtml = alreadyAdded
              ? '<span class="dev-picker-tag">已添加</span>'
              : !canPass
                ? `<span class="dev-picker-tag-wrap"><span class="dev-picker-tag">不可直通</span><button class="setting-info-btn" style="width:18px;height:18px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:14px;">&#xE946;</span></button></span>`
                : '<span class="dev-picker-tag">可直通</span>';
            const tagName = disabled ? 'div' : 'button';
            return `
              <${tagName}
                class="dev-picker-row ${sel ? 'is-selected' : ''} ${disabled ? 'is-disabled' : ''}"
                ${disabled ? '' : `data-phys-optical="${escapeDeviceHtml(o.id)}" type="button"`}
              >
                <span class="dev-checkbox">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>
                <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;"><span class="fi">&#xE958;</span></div>
                <div style="min-width:0;">
                  <div style="font-size:14px;font-weight:400;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(o.model)}</div>
                  <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">
                    <span class="dev-b-sub-part">${escapeDeviceHtml(`光驱 ${o.number ?? idx}`)}</span><span class="dev-b-sub-part">${escapeDeviceHtml(o.busType || 'SATA')}</span><span class="dev-b-sub-part">${escapeDeviceHtml(o.mediaStatus || '无光盘')}</span>
                  </div>
                </div>
                <div class="dev-picker-meta-right">
                  ${tagHtml}
                  <span class="dev-status-muted">${escapeDeviceHtml(o.drive)}</span>
                </div>
              </${tagName}>
            `;
          }).join('');

  const selectorCard = headerRowsHtml ? `<div class="winui-card" style="margin-bottom:0;">${headerRowsHtml}</div>` : '';
  const physListArea =
    showOptical && generation !== 1
      ? opticalPickerHtml
      : `
        <div class="dev-picker-list">
          ${showOptical ? opticalPickerHtml : diskPickerHtml}
        </div>
      `;

  return `${selectorCard}${physListArea}`;
}

function renderStorageSlotGridHtml({
  slotMeta,
  controllerType,
  controllerNumber,
  location,
  typeAttr = 'data-st-ctrl-type',
  numberId = 'stCtrlNumberSelect',
  locationId = 'stCtrlLocationSelect',
  disabled = false
}) {
  const supportsScsi = slotMeta.types.includes('SCSI');
  const supportsIde = slotMeta.types.includes('IDE');
  const selDisabledAttr = disabled ? 'disabled' : '';

  return `
    <div class="dev-slot-grid">
      <div class="dev-field-col">
        <label class="dev-field-lbl">控制器</label>
        <div class="isa-pill-track">
          <button class="isa-pill-btn ${controllerType === 'SCSI' ? 'active' : ''}" ${typeAttr}="SCSI" ${disabled || !supportsScsi ? 'disabled' : ''} type="button">SCSI</button>
          <button class="isa-pill-btn ${controllerType === 'IDE' ? 'active' : ''}" ${typeAttr}="IDE" ${disabled || !supportsIde ? 'disabled' : ''} type="button">IDE</button>
        </div>
      </div>
      <div class="dev-field-col">
        <label class="dev-field-lbl">编号</label>
        <select class="winui-select" id="${numberId}" ${selDisabledAttr}>
          ${slotMeta.numbers.map((n) => `<option value="${n}" ${Number(controllerNumber) === n ? 'selected' : ''}>控制器 ${n}</option>`).join('')}
        </select>
      </div>
      <div class="dev-field-col">
        <label class="dev-field-lbl">位置</label>
        <select class="winui-select" id="${locationId}" ${selDisabledAttr}>
          ${
            slotMeta.locs.length > 0
              ? slotMeta.locs.map((loc) => `<option value="${loc}" ${Number(location) === loc ? 'selected' : ''}>位置 ${loc}</option>`).join('')
              : '<option value="" disabled selected>无空闲位置</option>'
          }
        </select>
      </div>
    </div>
  `;
}

function renderManualSlotGridHtml({ f, slotMeta }) {
  return renderStorageSlotGridHtml({
    slotMeta,
    controllerType: f.controllerType,
    controllerNumber: f.controllerNumber,
    location: f.location
  });
}

function renderSlotCardHtml({ f, slotMeta, activeSlot, generation, running, batchCount = 1, renderSettingLabelHtml }) {
  const autoPreview =
    f.autoLocation && activeSlot
      ? batchCount > 1
        ? `${activeSlot.controllerType} 控制器 ${activeSlot.controllerNumber}（起始位置 ${activeSlot.location}）`
        : `${activeSlot.controllerType} 控制器 ${activeSlot.controllerNumber}（位置 ${activeSlot.location}）`
      : '';
  const autoSlotHelp = '开启后自动分配可用控制器与位置，关闭后可手动指定控制器、编号和插槽位置。';

  return `
    <div class="winui-card" style="margin-bottom:0;">
      <div class="winui-card-row">
        ${
          typeof renderSettingLabelHtml === 'function'
            ? renderSettingLabelHtml('自动选择插槽', autoSlotHelp)
            : '<div class="setting-row-title">自动选择插槽</div>'
        }
        <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
          ${autoPreview ? `<span style="font-size:12.5px;color:var(--TextFillColorSecondaryBrush);">${escapeDeviceHtml(autoPreview)}</span>` : ''}
          <div class="winui-switch ${f.autoLocation ? 'on' : ''}" id="stAutoSlotSwitch" data-custom-switch="true" role="switch" aria-checked="${f.autoLocation}">
            <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
          </div>
        </div>
      </div>
      ${!f.autoLocation ? renderManualSlotGridHtml({ f, slotMeta }) : ''}
    </div>
  `;
}

function renderStorageAddLayoutHtml({ state, variant, f, intent, effectiveDriveType, slotMeta, activeSlot, generation, running, items, HOST_PHYSICAL_DISKS, HOST_OPTICAL_DRIVES, renderSettingLabelHtml, addActionBtnsHtml = '', setPageTabsTrailingAction = null }) {
  const { driveType: matrixDrive, sourceMode: matrixSource } = deriveMatrixFromState(state, f);
  const hideSlotBecauseGen2Optical = intent === 'physical' && f.physicalKind === 'optical' && generation !== 1;
  const gen1RunningDvdBlocked = generation === 1 && running && effectiveDriveType === 'DvdDrive';
  const hideSlotCard = hideSlotBecauseGen2Optical || gen1RunningDvdBlocked;
  const pivotOpts = { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction };

  let topNavHtml = '';
  let headerRowsHtml = '';

  if (variant === 'pivot-3x2') {
    const sourceTabs = [
      { key: 'existing', icon: '&#xEDA2;', label: '挂载现有' },
      { key: 'create', icon: '&#xE710;', label: '新建 / 打包' },
      { key: 'physical', icon: '&#xEC59;', label: '物理直通' }
    ];
    topNavHtml = renderPivotTrackHtml(
      sourceTabs
        .map(
          (t) =>
            `<button class="st-pivot-btn ${matrixSource === t.key ? 'active' : ''}" data-st-matrix-source="${t.key}" type="button" role="tab" aria-selected="${matrixSource === t.key}"><span class="fi" style="font-size:13.5px;">${t.icon}</span><span>${t.label}</span></button>`
        )
        .join(''),
      addActionBtnsHtml,
      pivotOpts
    );
    headerRowsHtml = renderMatrixDriveRowHtml({ matrixDrive, matrixSource, generation });
  } else if (variant === 'matrix-card') {
    setPageTabsTrailingAction?.(addActionBtnsHtml, null);
    headerRowsHtml =
      renderMatrixDriveRowHtml({ matrixDrive, matrixSource, generation }) +
      renderMatrixSourceRowHtml({ matrixDrive, matrixSource, generation });
  } else {
    // Default: 'pivot-2x3' — 顶部「硬盘 / 光驱」2 Pivot + 卡内首行 3 来源
    topNavHtml = renderPivotTrackHtml(
      `
        <button class="st-pivot-btn ${matrixDrive === 'HardDisk' ? 'active' : ''}" data-st-matrix-drive="HardDisk" type="button" role="tab" aria-selected="${matrixDrive === 'HardDisk'}">
          <span class="fi" style="font-size:15px;">&#xEDA2;</span>
          <span>硬盘</span>
        </button>
        <button class="st-pivot-btn ${matrixDrive === 'DvdDrive' ? 'active' : ''}" data-st-matrix-drive="DvdDrive" type="button" role="tab" aria-selected="${matrixDrive === 'DvdDrive'}">
          <span class="fi" style="font-size:15px;">&#xE958;</span>
          <span>光驱</span>
        </button>
      `,
      addActionBtnsHtml,
      pivotOpts
    );
    headerRowsHtml = renderMatrixSourceRowHtml({ matrixDrive, matrixSource, generation });
  }

  const bodyRowsHtml = renderStorageAddBodyRowsHtml({
    f,
    intent,
    effectiveDriveType,
    generation,
    items,
    HOST_PHYSICAL_DISKS,
    HOST_OPTICAL_DRIVES,
    headerRowsHtml,
    renderSettingLabelHtml
  });
  const gen1RunningDvdNoticeHtml = gen1RunningDvdBlocked
    ? renderStorageInlineBannerHtml({
        severity: 'warning',
        text: '第 1 代虚拟机运行中不支持热添加光驱，请先关机'
      })
    : '';
  const batchCount =
    intent === 'physical'
      ? f.physicalKind === 'optical'
        ? (f.selectedPhysicalOpticalIds?.length || 0)
        : (f.selectedPhysicalDiskNumbers?.length || 0)
      : 1;
  const bottomActionsHtml = topNavHtml || variant === 'matrix-card'
    ? ''
    : `
      <div class="dev-action-row" style="justify-content:flex-end;">
        ${addActionBtnsHtml}
      </div>
    `;

  return `
    <div class="dev-stack">
      ${topNavHtml}
      ${bodyRowsHtml}
      ${gen1RunningDvdNoticeHtml}
      ${hideSlotCard ? '' : renderSlotCardHtml({ f, slotMeta, activeSlot, generation, running, batchCount, renderSettingLabelHtml })}
      ${bottomActionsHtml}
    </div>
  `;
}

function ensureStorageSettingsDraft(state, vm, item) {
  const prev = state.storageSettingsDraft;
  if (prev && prev.vmId === vm.id && prev.itemId === item.id) {
    return prev;
  }
  const vhdMeta = normalizeVirtualDiskType(item);
  const capGb = Math.max(1, Math.round(parseStorageSizeGb(item.capacityText || item.sizeText) || 128));
  const rawItemPath = String(item.path || 'D:\\Hyper-V\\Virtual Hard Disks\\disk.vhdx');
  const defaultExportPath = /\.(vhdx?|vhd)$/i.test(rawItemPath)
    ? rawItemPath.replace(/(?:_diff)?(\.(?:vhdx?|vhd))$/i, '_full$1')
    : `${rawItemPath}_full.vhdx`;
  const draft = {
    vmId: vm.id,
    itemId: item.id,
    parentPath: item.parentPath || '',
    ignoreParentId: false,
    exportOpen: false,
    exportPath: defaultExportPath,
    mergeDepth: 1,
    mergeConfirm: false,
    resizeGb: String(capGb),
    targetVhdType: vhdMeta.vhdType === 'Fixed' ? 'Fixed' : 'Dynamic',
    mediaPath: item.path || '',
    controllerType: item.controllerType || 'SCSI',
    controllerNumber: Number(item.controllerNumber ?? 0),
    controllerLocation: Number(item.controllerLocation ?? 0),
    activeTab: 'disk'
  };
  state.storageSettingsDraft = draft;
  return draft;
}

function inspectVirtualDiskAccessState(item, { running = false, vm = null, items = [] } = {}) {
  const vmStateRaw = String(vm?.state || '').toLowerCase();
  const isSavedOrPaused =
    vmStateRaw === 'saved' ||
    vmStateRaw === 'paused' ||
    vm?.saved === true ||
    vm?.paused === true;
  const isActiveVm = Boolean(running) || isSavedOrPaused;
  const isVhd = /\.vhd$/i.test(item?.path || '');
  const vhdMeta = normalizeVirtualDiskType(item);
  const isDifferencing = vhdMeta.vhdType === 'Differencing';
  const isFixed = vhdMeta.vhdType === 'Fixed';
  const canOnlineExpand = Boolean(running) && !isSavedOrPaused && !isDifferencing && item?.controllerType === 'SCSI' && !isVhd;
  const lockInfo = resolveVirtualDiskLockInfo(item, items);

  const allowEditSlot = !isActiveVm;
  const allowEditMedia = item?.driveType === 'DvdDrive' ? !isSavedOrPaused : !isActiveVm;

  if (lockInfo.kind === 'missing') {
    return {
      kind: 'missing',
      detail: lockInfo.detail,
      isSavedOrPaused,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: allowEditSlot,
      canEditMedia: allowEditMedia,
      bannerSeverity: 'error',
      bannerText: '未找到虚拟磁盘文件',
      bannerAction: { id: 'stSetLocateMediaBtn', label: '定位路径' }
    };
  }

  if (isSavedOrPaused) {
    return {
      kind: 'vm-saved',
      detail: '',
      isSavedOrPaused: true,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: false,
      canEditMedia: false,
      bannerSeverity: null,
      bannerText: '',
      bannerAction: null
    };
  }

  if (running) {
    return {
      kind: 'running',
      detail: '',
      isSavedOrPaused: false,
      canOpenFile: false,
      canExpand: canOnlineExpand,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: false,
      canEditMedia: false,
      bannerSeverity: null,
      bannerText: '',
      bannerAction: null
    };
  }

  if (lockInfo.kind === 'host-mounted') {
    return {
      kind: 'host-mounted',
      detail: lockInfo.detail,
      isSavedOrPaused: false,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: !isFixed,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: true,
      canEditMedia: true,
      bannerSeverity: 'warning',
      bannerText: isDifferencing
        ? '已挂载到宿主机，卸载后可导出、合并或删除'
        : '已挂载到宿主机，卸载后可调整配置或删除',
      bannerAction: { id: 'stSetDismountHostBtn', label: '卸载挂载' }
    };
  }

  if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process') {
    const ownerText = lockInfo.kind === 'locked-vm'
      ? `“${lockInfo.detail || '其他虚拟机'}”`
      : `宿主进程（${lockInfo.detail || '外部进程'}）`;
    return {
      kind: lockInfo.kind,
      detail: lockInfo.detail,
      isSavedOrPaused: false,
      canOpenFile: false,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: false,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: true,
      canEditMedia: true,
      bannerSeverity: 'warning',
      bannerText: `正被${ownerText}占用，暂不可修改`,
      bannerAction: { id: 'stSetRecheckDiskAccessBtn', label: '重新检测' }
    };
  }

  if (lockInfo.kind === 'parent-in-use') {
    return {
      kind: 'parent-in-use',
      detail: lockInfo.detail,
      isSavedOrPaused: false,
      canOpenFile: true,
      canExpand: false,
      canShrink: false,
      canChangeType: false,
      canCompact: false,
      canUpgradeVhdx: false,
      canExport: isDifferencing,
      canMerge: false,
      canEditParentPath: false,
      canDeleteFile: false,
      canEditSlot: true,
      canEditMedia: true,
      bannerSeverity: 'warning',
      bannerText: `正作为“${lockInfo.detail || '其他差异磁盘'}”的父盘，部分操作已锁定`,
      bannerAction: null
    };
  }

  return {
    kind: 'none',
    detail: '',
    isSavedOrPaused: false,
    canOpenFile: true,
    canExpand: true,
    canShrink: !isVhd,
    canChangeType: true,
    canCompact: !isFixed,
    canUpgradeVhdx: isVhd && !isDifferencing,
    canExport: isDifferencing,
    canMerge: isDifferencing,
    canEditParentPath: isDifferencing,
    canDeleteFile: true,
    canEditSlot: true,
    canEditMedia: true,
    bannerSeverity: null,
    bannerText: '',
    bannerAction: null
  };
}

function inspectDiskPartitionLayout(item, access, curGb) {
  if (!access?.canOpenFile) {
    return { readable: false, mode: 'unavailable', floorGb: curGb };
  }
  const p = String(item?.path || '').trim();
  const explicitMode = String(item?.partitionMode || '').trim();
  let mode = explicitMode || 'ntfs';
  if (!explicitMode) {
    if (/(?:linux|ubuntu|debian|ext4|wsl|alpine|arch)/i.test(p)) mode = 'linux';
    else if (/(?:bitlocker|encrypted|fve)/i.test(p)) mode = 'bitlocker';
    else if (/(?:empty|raw|blank|uninit)/i.test(p)) mode = 'empty';
    else if (/(?:corrupt|damage)/i.test(p)) mode = 'corrupt';
    else mode = 'ntfs';
  }

  let floorGb;
  if (Number.isFinite(Number(item?.shrinkFloorGb))) {
    floorGb = Math.max(4, Math.min(curGb, Math.round(Number(item.shrinkFloorGb))));
  } else if (mode === 'empty') {
    floorGb = Math.min(curGb, 4);
  } else if (/(?:full[-_]?part|no[-_]?free|nospace)/i.test(p)) {
    floorGb = curGb;
  } else {
    floorGb = Math.min(curGb, Math.max(16, Math.round(curGb * 0.5)));
  }

  return { readable: mode !== 'corrupt', mode, floorGb };
}

function inspectStorageResizeState({ item, targetGbText, running, vm = null, items = [], access = null }) {
  const curGb = Math.max(1, Math.round(parseStorageSizeGb(item.capacityText || item.sizeText) || 128));
  const raw = String(targetGbText ?? '').trim();
  const isInt = /^\d+$/.test(raw);
  const parsed = isInt ? Number.parseInt(raw, 10) : NaN;
  const isVhd = /\.vhd$/i.test(item.path || '');
  const effAccess = access || inspectVirtualDiskAccessState(item, { running, vm, items });
  const canOnlineExpand = item.controllerType === 'SCSI' && !isVhd;

  if (!effAccess.canExpand && !effAccess.canShrink) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: true,
      curGb,
      parsed
    };
  }
  if (!raw || !isInt || !Number.isFinite(parsed) || parsed < 1) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed: curGb
    };
  }
  if (parsed === curGb) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed
    };
  }
  if (parsed > curGb) {
    const withinLimit = !isVhd || parsed <= 2040;
    return {
      severity: null,
      text: '',
      canApply: withinLimit,
      sliderDisabled: false,
      curGb,
      parsed
    };
  }
  if (isVhd || running || parsed < 4) {
    return {
      severity: null,
      text: '',
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed
    };
  }

  const layout = inspectDiskPartitionLayout(item, effAccess, curGb);
  if (!layout.readable || layout.mode === 'corrupt' || layout.floorGb >= curGb || parsed < layout.floorGb) {
    return {
      severity: 'error',
      text: '收缩到此容量之下，会导致文件系统被截断。',
      canApply: false,
      sliderDisabled: false,
      curGb,
      parsed
    };
  }
  return {
    severity: null,
    text: '',
    canApply: true,
    sliderDisabled: false,
    curGb,
    parsed
  };
}

function inspectSettingsMediaPathState(item, pathStr) {
  const isDvd = item.driveType === 'DvdDrive';
  const raw = String(pathStr || '').trim();
  if (!isDvd && !raw) {
    return { severity: 'error', text: '虚拟硬盘路径不能为空', valid: false };
  }
  if (!raw) {
    return { severity: null, text: '', valid: true };
  }
  const extOk = isDvd ? /\.iso$/i.test(raw) : /\.vhdx?$/i.test(raw);
  if (!extOk) {
    return {
      severity: 'error',
      text: isDvd ? '仅支持 .iso 映像文件' : '仅支持 .vhd / .vhdx 文件',
      valid: false
    };
  }
  const lockInfo = inferVirtualDiskLockFromPath(raw);
  if (lockInfo.kind === 'missing') {
    return { severity: 'error', text: isDvd ? '未找到该 ISO 映像文件' : '未找到该虚拟磁盘文件', valid: false };
  }
  if (!isDvd) {
    if (lockInfo.kind === 'host-mounted') {
      return { severity: 'warning', text: '目标磁盘已在宿主机挂载，应用后需卸载才能修改容量或删除', valid: true };
    }
    if (lockInfo.kind === 'locked-vm' || lockInfo.kind === 'locked-process') {
      return { severity: 'warning', text: '目标磁盘正被占用锁定，应用后暂不可修改容量或压缩', valid: true };
    }
    if (lockInfo.kind === 'parent-in-use') {
      return { severity: 'warning', text: '目标磁盘正被作为父盘依赖，应用后将锁定容量与类型修改', valid: true };
    }
  }
  return { severity: null, text: '', valid: true };
}

function computeStorageSettingsApplyState({ item, draft, items, vm = null, generation, running }) {
  const meta = resolveStorageTypeMeta(item);
  const access = !meta.isPhysical && !meta.isDvd
    ? inspectVirtualDiskAccessState(item, { running, vm, items })
    : {
        kind: running ? 'running' : 'none',
        isSavedOrPaused: false,
        canEditSlot: !running,
        canEditMedia: item.driveType === 'DvdDrive' ? true : !running,
        canDeleteFile: !running,
        bannerSeverity: running ? 'warning' : null,
        bannerText: running ? (meta.isDvd ? '运行中仅支持更换或弹出 ISO 映像' : '关闭虚拟机后可调整控制器插槽') : '',
        bannerAction: null
      };

  const slotDisabled = !access.canEditSlot;
  const otherItems = items.filter((x) => x.id !== item.id);
  const slotForm = {
    controllerType: draft.controllerType,
    controllerNumber: draft.controllerNumber,
    location: draft.controllerLocation
  };
  const slotMeta = ensureSelectedStorageSlot(slotForm, generation, false, item.driveType, otherItems);
  draft.controllerType = slotForm.controllerType;
  draft.controllerNumber = slotForm.controllerNumber;
  draft.controllerLocation = slotForm.location;
  const slotDirty =
    !slotDisabled &&
    slotMeta.locs.length > 0 &&
    (slotForm.controllerType !== item.controllerType ||
      Number(slotForm.controllerNumber) !== Number(item.controllerNumber) ||
      Number(slotForm.location) !== Number(item.controllerLocation));

  const mediaLocked = !access.canEditMedia;
  const mediaState = !meta.isPhysical ? inspectSettingsMediaPathState(item, draft.mediaPath) : { valid: true, text: '' };
  const mediaDirty =
    !meta.isPhysical &&
    !mediaLocked &&
    String(draft.mediaPath || '').trim() !== String(item.path || '').trim();
  const mediaError = mediaDirty && !mediaState.valid;

  const isHardDisk = !meta.isPhysical && !meta.isDvd;
  const vhdMeta = normalizeVirtualDiskType(item);
  const isDifferencing = isHardDisk && vhdMeta.vhdType === 'Differencing';

  let parentDirty = false;
  let parentError = false;
  let parentInsp = null;
  let savedParentInsp = null;
  if (isDifferencing) {
    parentInsp = inspectParentDiskState(
      { parentPath: draft.parentPath, ignoreParentId: draft.ignoreParentId },
      { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath }
    );
    savedParentInsp = inspectParentDiskState(
      { parentPath: item.parentPath },
      { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath }
    );
    const nextParent = String(draft.parentPath || '').trim();
    const savedParent = String(item.parentPath || '').trim();
    parentDirty = Boolean(access.canEditParentPath) && Boolean(nextParent) && nextParent !== savedParent;
    parentError =
      Boolean(access.canEditParentPath) &&
      nextParent !== savedParent &&
      (!nextParent || parentInsp.severity === 'error' || (Boolean(parentInsp.idMismatch) && !draft.ignoreParentId));
  }

  let resizeDirty = false;
  let resizeError = false;
  let resizeInsp = null;
  let typeDirty = false;
  if (isHardDisk && !isDifferencing) {
    resizeInsp = inspectStorageResizeState({ item, targetGbText: draft.resizeGb, running, vm, items, access });
    resizeDirty =
      !resizeInsp.sliderDisabled &&
      String(draft.resizeGb ?? '').trim() !== String(resizeInsp.curGb);
    resizeError = resizeDirty && !resizeInsp.canApply;
    typeDirty = Boolean(access.canChangeType) && draft.targetVhdType !== vhdMeta.vhdType;
  }

  const hasDirty = Boolean(slotDirty || mediaDirty || parentDirty || resizeDirty || typeDirty);
  const hasError = Boolean(mediaError || parentError || resizeError);
  return {
    meta,
    access,
    slotMeta,
    slotDisabled,
    slotDirty,
    mediaState,
    mediaDirty,
    mediaError,
    vhdMeta,
    isDifferencing,
    parentInsp,
    savedParentInsp,
    parentDirty,
    parentError,
    resizeInsp,
    resizeDirty,
    resizeError,
    typeDirty,
    hasDirty,
    hasError,
    canApply: hasDirty && !hasError
  };
}

function renderStorageSettingsActionsHtml(canApply) {
  return `
    <button class="winui-btn" id="stSettingsBackBtn" type="button">返回</button>
    <button class="winui-btn accent" id="stSettingsApplyBtn" type="button" ${canApply ? '' : 'disabled'}>应用</button>
  `;
}

function renderStorageSettingsSubpageHtml({
  state,
  vm,
  item,
  items,
  generation,
  running,
  renderSettingLabelHtml,
  setPageTabsTrailingAction = null
}) {
  const draft = ensureStorageSettingsDraft(state, vm, item);
  const st = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running });
  const {
    meta,
    access,
    slotMeta,
    slotDisabled,
    mediaState,
    vhdMeta,
    isDifferencing,
    parentInsp,
    parentError,
    savedParentInsp,
    resizeInsp
  } = st;
  const isVhd = /\.vhd$/i.test(item.path || '');
  const actionBtnsHtml = renderStorageSettingsActionsHtml(st.canApply);
  const slotGridHtml = renderStorageSlotGridHtml({
    slotMeta,
    controllerType: draft.controllerType,
    controllerNumber: draft.controllerNumber,
    location: draft.controllerLocation,
    typeAttr: 'data-st-set-ctrl-type',
    numberId: 'stSetCtrlNumberSelect',
    locationId: 'stSetCtrlLocationSelect',
    disabled: slotDisabled
  });

  if (meta.isPhysical) {
    setPageTabsTrailingAction?.(actionBtnsHtml, null);
    const topNoticeHtml = item.isPassthroughStale
      ? renderStorageInlineBannerHtml({
          severity: 'warning',
          text: '物理直通引用已失效',
          actionHtml: '<button class="winui-btn st-pinspect-fix-btn" id="stSetRecheckPhysBtn" type="button">重新检测</button>'
        })
      : '';

    return `
      <div class="dev-stack">
        ${topNoticeHtml}
        <div class="winui-card" style="margin-bottom:0;">
          ${slotGridHtml}
        </div>
      </div>
    `;
  }

  if (meta.isDvd) {
    setPageTabsTrailingAction?.(actionBtnsHtml, null);
    const deleteFileDisabled = running;
    const canEditDvdMedia = access?.canEditMedia !== false;
    const topNoticeHtml = '';

    return `
      <div class="dev-stack">
        ${topNoticeHtml}
        <div class="winui-card" style="margin-bottom:0;">
          <div class="st-field-stack">
            <div class="st-field-head">
              <span class="st-field-title">ISO 映像路径</span>
            </div>
            <div class="st-input-group">
              <input type="text" class="winui-textbox is-mono" id="stSetMediaInput" value="${escapeDeviceHtml(draft.mediaPath)}" placeholder="D:\\ISO\\system.iso（可留空弹出介质）" ${canEditDvdMedia ? '' : 'disabled'} />
              <button class="winui-btn" id="stSetMediaBrowseBtn" type="button" ${canEditDvdMedia ? '' : 'disabled'}>浏览</button>
              ${item.hasIsoMedia && canEditDvdMedia ? '<button class="winui-btn" id="stSetClearMediaBtn" type="button">清空介质</button>' : ''}
            </div>
            <div id="stSetMediaInspectHost">${mediaState.text ? renderStorageInlineBannerHtml(mediaState) : ''}</div>
          </div>
          ${slotGridHtml}
          ${
            item.hasIsoMedia
              ? `
                <div class="winui-card-row ${deleteFileDisabled ? 'is-row-disabled' : ''}">
                  <div class="setting-row-title">彻底删除 ISO 文件</div>
                  <button class="winui-btn danger" id="stSetDeleteToggleBtn" type="button" ${deleteFileDisabled ? 'disabled title="需要先关闭虚拟机"' : ''}>删除</button>
                </div>
              `
              : ''
          }
        </div>
      </div>
    `;
  }

  const activeTab = draft.activeTab === 'mount' ? 'mount' : 'disk';
  const isFixed = vhdMeta.vhdType === 'Fixed';
  const parentChainBroken = savedParentInsp?.severity === 'error';
  const savedParentLocked = savedParentInsp?.severity === 'warning' && savedParentInsp?.title === '父盘文件正被占用';
  const hasSavedParent = Boolean(String(item.parentPath || '').trim());
  const exportDisabled = !isDifferencing || !access.canExport || !hasSavedParent || parentChainBroken || savedParentLocked;
  const mergeDisabled = !isDifferencing || !access.canMerge || !hasSavedParent || parentChainBroken || savedParentLocked;
  const parentEditDisabled = !access.canEditParentPath;
  const mediaEditDisabled = !access.canEditMedia;
  const typeChangeDisabled = !access.canChangeType;
  const upgradeVhdxDisabled = !access.canUpgradeVhdx;

  const resizeNum = Math.max(1, Number.parseInt(String(draft.resizeGb || resizeInsp?.curGb || 128), 10) || 128);
  const capPos = getCapacityStopPos(resizeNum);
  const capRatio = capPos / Math.max(1, ST_CAPACITY_STOPS.length - 1);
  const capEquiv = formatCapacityEquiv(resizeNum);
  const compactDisabled = !access.canCompact || isFixed;
  const deleteFileDisabled = !access.canDeleteFile;

  const compactDescText = isFixed
    ? '固定大小磁盘不支持压缩体积。'
    : access.kind === 'host-mounted'
      ? '已在宿主机挂载，压缩将直接执行文件系统感知回收。'
      : !access.canCompact
        ? access.kind === 'running'
          ? '关闭虚拟机后可执行压缩回收空间。'
          : '磁盘文件当前无法独占访问，暂不支持压缩回收。'
        : '回收未分配空闲块以缩小宿主机磁盘文件体积。';

  const exportDescText = parentChainBroken
    ? '差异链断裂，请先修复有效父盘路径后再导出。'
    : savedParentLocked
      ? '父盘文件正被占用，解除占用后可执行导出。'
      : !access.canExport
        ? '请先关机并确保当前磁盘文件未处于占用或挂载状态。'
        : '将整条父盘链与当前增量合成为新的独立虚拟磁盘文件，不改动现有差异链与父盘。';

  const mergeDescText = parentChainBroken
    ? '差异链断裂，请先修复有效父盘路径后再合并。'
    : savedParentLocked
      ? '父盘文件正被占用，解除占用后可执行合并。'
      : !access.canMerge
        ? '请先关机并确保当前磁盘与父盘均未处于占用或挂载状态。'
        : '将增量写入所选父盘并清理已并入的差异磁盘，同时自动切换当前磁盘挂载路径。';

  const showBannerAction =
    access.bannerAction && !(access.bannerAction.id === 'stSetLocateMediaBtn' && activeTab === 'mount');
  const topNoticeHtml = access.bannerText
    ? renderStorageInlineBannerHtml({
        severity: access.bannerSeverity || 'warning',
        text: access.bannerText,
        actionHtml: showBannerAction
          ? `<button class="winui-btn st-pinspect-fix-btn" id="${access.bannerAction.id}" type="button">${access.bannerAction.label}</button>`
          : ''
      })
    : '';

  const settingsTabsHtml = renderPivotTrackHtml(
    `
      <button
        class="st-pivot-btn ${activeTab === 'disk' ? 'active' : ''}"
        data-st-settings-tab="disk"
        type="button"
        role="tab"
        aria-selected="${activeTab === 'disk'}"
      >
        <span class="fi" style="font-size:14px;">&#xE90F;</span>
        <span>编辑</span>
      </button>
      <button
        class="st-pivot-btn ${activeTab === 'mount' ? 'active' : ''}"
        data-st-settings-tab="mount"
        type="button"
        role="tab"
        aria-selected="${activeTab === 'mount'}"
      >
        <span class="fi" style="font-size:14px;">&#xE71B;</span>
        <span>路径</span>
      </button>
    `,
    actionBtnsHtml,
    { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction }
  );

  const deleteDiskSectionHtml = `
    <div class="winui-card-row">
      <div class="setting-row-title">彻底删除磁盘文件</div>
      <button class="winui-btn danger" id="stSetDeleteToggleBtn" type="button" ${deleteFileDisabled ? 'disabled' : ''}>删除</button>
    </div>
  `;

  const activeChainNodes =
    isDifferencing && !parentError && Array.isArray(parentInsp?.chain) && parentInsp.chain.length >= 2
      ? parentInsp.chain
      : isDifferencing && Array.isArray(savedParentInsp?.chain) && savedParentInsp.chain.length >= 2
        ? savedParentInsp.chain
        : [];
  const mergeAncestors = activeChainNodes.slice(1).map((node, idx) => ({
    depth: idx + 1,
    name: node.name || `父盘 ${idx + 1}`,
    path: node.path || node.name || ''
  }));
  if (isDifferencing && mergeAncestors.length === 0) {
    const fallbackParent = String(draft.parentPath || item.parentPath || '').trim();
    mergeAncestors.push({
      depth: 1,
      name: formatStorageFileName(fallbackParent, 'parent.vhdx'),
      path: fallbackParent
    });
  }
  const selectedMergeDepth = Math.min(
    Math.max(1, Number(draft.mergeDepth) || 1),
    Math.max(1, mergeAncestors.length)
  );
  draft.mergeDepth = selectedMergeDepth;
  const selectedMergeAncestor = mergeAncestors[selectedMergeDepth - 1] || mergeAncestors[0];
  const exportPathTrimmed = String(draft.exportPath || '').trim();
  const exportPathValid = /\.(vhdx?|vhd)$/i.test(exportPathTrimmed);

  const diskToolsCardHtml = isDifferencing
    ? `
      <div class="winui-card" style="margin-bottom:0;">
        <div class="st-field-stack">
          <div class="st-field-head">
            ${renderSettingLabelHtml('父盘路径', '重新定位差异磁盘父盘。容量与扇区格式由父盘继承，如需调整容量请先导出完整磁盘或合并到父盘。')}
          </div>
          <div class="st-input-group">
            <input type="text" class="winui-textbox is-mono" id="stSetParentInput" value="${escapeDeviceHtml(draft.parentPath)}" placeholder="输入父盘路径 (.vhd / .vhdx)" ${parentEditDisabled ? 'disabled' : ''} />
            <button class="winui-btn" id="stSetParentBrowseBtn" type="button" ${parentEditDisabled ? 'disabled' : ''}>浏览</button>
          </div>
          <div id="stSetParentInspectHost">${access.kind === 'running' || access.kind === 'vm-saved' ? '' : renderParentInspectHtml({ parentPath: draft.parentPath, newDiskPath: item.path, ignoreParentId: draft.ignoreParentId }, { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath })}</div>
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml('导出完整磁盘', exportDescText)}
          <button class="winui-btn" id="stSetExportToggleBtn" type="button" ${exportDisabled ? 'disabled' : ''}>导出</button>
        </div>
        ${
          draft.exportOpen && !exportDisabled
            ? `
              <div class="st-field-stack" style="background:var(--SubtleFillColorTertiaryBrush);">
                <div class="st-field-head">
                  <span class="st-field-title">导出目标路径</span>
                </div>
                <div class="st-input-group">
                  <input type="text" class="winui-textbox is-mono" id="stSetExportPathInput" value="${escapeDeviceHtml(draft.exportPath)}" placeholder="D:\\Hyper-V\\Virtual Hard Disks\\exported_full.vhdx" />
                  <button class="winui-btn" id="stSetExportBrowseBtn" type="button">浏览</button>
                </div>
                <div style="display:flex;align-items:center;justify-content:flex-end;gap:8px;margin-top:4px;">
                  <button class="winui-btn" id="stSetExportCancelBtn" type="button">取消</button>
                  <button class="winui-btn accent" id="stSetExportConfirmBtn" type="button" ${exportPathValid ? '' : 'disabled'}>开始导出</button>
                </div>
              </div>
            `
            : ''
        }
        <div class="winui-card-row">
          ${renderSettingLabelHtml('合并到父盘', mergeDescText)}
          <button class="winui-btn" id="stSetMergeBtn" type="button" ${mergeDisabled ? 'disabled' : ''}>合并</button>
        </div>
        ${
          draft.mergeConfirm && !mergeDisabled
            ? `
              <div class="st-field-stack" style="background:var(--SubtleFillColorTertiaryBrush);">
                <div class="st-mchain-list" role="radiogroup" aria-label="选择合并目标父盘">
                  <div class="st-mchain-node">
                    <div class="st-mchain-rail">
                      <span class="st-mchain-dot is-source"></span>
                      <span class="st-mchain-line is-active"></span>
                    </div>
                    <div class="st-mchain-card is-source" title="${escapeDeviceHtml(item.path || '')}">
                      <div class="st-mchain-main">
                        <span class="st-mchain-badge">当前</span>
                        <span class="st-mchain-name">${escapeDeviceHtml(item.displayName)}</span>
                      </div>
                    </div>
                  </div>
                  ${mergeAncestors
                    .map((anc, idx) => {
                      const d = anc.depth;
                      const isTarget = d === selectedMergeDepth;
                      const isPassThrough = d < selectedMergeDepth;
                      const isLast = idx === mergeAncestors.length - 1;
                      const stateCls = isTarget ? 'is-target' : isPassThrough ? 'is-passthrough' : 'is-untouched';
                      const dotCls = isTarget ? 'is-target' : isPassThrough ? 'is-passthrough' : '';
                      const lineCls = d < selectedMergeDepth ? 'is-active' : 'is-dim';
                      const statusText = isTarget ? '写入目标' : isPassThrough ? '并入' : '';
                      const badgeText = isLast && mergeAncestors.length > 1 ? '根父盘' : `深度 ${d}`;
                      return `
                        <div class="st-mchain-node">
                          <div class="st-mchain-rail">
                            <span class="st-mchain-dot ${dotCls}"></span>
                            ${isLast ? '' : `<span class="st-mchain-line ${lineCls}"></span>`}
                          </div>
                          <button
                            type="button"
                            class="st-mchain-card ${stateCls}"
                            data-st-merge-depth="${d}"
                            title="${escapeDeviceHtml(anc.path)}"
                            role="radio"
                            aria-checked="${isTarget}"
                          >
                            <div class="st-mchain-main">
                              <span class="st-mchain-badge">${badgeText}</span>
                              <span class="st-mchain-name">${escapeDeviceHtml(anc.name)}</span>
                            </div>
                            ${statusText ? `<span class="st-mchain-status">${statusText}</span>` : ''}
                          </button>
                        </div>
                      `;
                    })
                    .join('')}
                </div>
                ${renderStorageInlineBannerHtml({
                  severity: 'warning',
                  text: `将改写“${selectedMergeAncestor?.name || ''}”并删除原差异磁盘，完成后自动切换磁盘路径`,
                  actionHtml: `
                    <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
                      <button class="winui-btn st-pinspect-fix-btn" id="stSetMergeCancelBtn" type="button">取消</button>
                      <button class="winui-btn danger st-pinspect-fix-btn" id="stSetMergeConfirmBtn" type="button">确认合并</button>
                    </div>
                  `
                })}
              </div>
            `
            : ''
        }
        <div class="winui-card-row">
          ${renderSettingLabelHtml('释放空间', compactDescText)}
          <button class="winui-btn" id="stSetCompactBtn" type="button" ${compactDisabled ? 'disabled' : ''}>压缩</button>
        </div>
        ${deleteDiskSectionHtml}
      </div>
    `
    : `
      <div class="winui-card" style="margin-bottom:0;">
        <div class="st-slider-block">
          <div class="energy-card-head">
            ${renderSettingLabelHtml('修改容量', '自动检测分区末尾与安全收缩下限，.vhd 不支持收缩，SCSI .vhdx 支持联机扩展。')}
            <div class="energy-val-inline">
              <input
                type="text"
                class="energy-num-input compact-num"
                id="stSetResizeInput"
                value="${escapeDeviceHtml(draft.resizeGb)}"
                style="width:${Math.max(2, String(draft.resizeGb || '0').length + 0.5)}ch;"
                ${resizeInsp.sliderDisabled ? 'disabled' : ''}
              />
              <span class="energy-num-unit">GB</span>
            </div>
          </div>
          ${renderEnergySliderTrackHtml({
            id: 'stSetResizeSlider',
            max: ST_CAPACITY_STOPS.length - 1,
            value: Math.round(capPos),
            ratio: capRatio,
            tooltipText: `${resizeNum} GB${capEquiv}`,
            tooltipId: 'stSetResizeTooltip',
            disabled: resizeInsp.sliderDisabled
          })}
          <div id="stSetResizeInspectHost">${resizeInsp.text ? renderStorageInlineBannerHtml({ severity: resizeInsp.severity || 'info', text: resizeInsp.text }) : ''}</div>
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml('修改类型', '动态扩展按需分配空间，固定大小一次性预分配全部空间。')}
          <div class="isa-pill-track inline-width" role="tablist">
            <button class="isa-pill-btn ${draft.targetVhdType === 'Dynamic' ? 'active' : ''}" data-st-set-vhdtype="Dynamic" type="button" ${typeChangeDisabled ? 'disabled' : ''}>动态扩展</button>
            <button class="isa-pill-btn ${draft.targetVhdType === 'Fixed' ? 'active' : ''}" data-st-set-vhdtype="Fixed" type="button" ${typeChangeDisabled ? 'disabled' : ''}>固定大小</button>
          </div>
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml('释放空间', compactDescText)}
          <button class="winui-btn" id="stSetCompactBtn" type="button" ${compactDisabled ? 'disabled' : ''}>压缩</button>
        </div>
        ${
          isVhd
            ? `
              <div class="winui-card-row">
                ${renderSettingLabelHtml('升级为 VHDX 格式', '转换为 .vhdx 容器以突破 2040 GB 容量限制并启用日志保护。')}
                <button class="winui-btn" id="stSetUpgradeVhdxBtn" type="button" ${upgradeVhdxDisabled ? 'disabled' : ''}>转换格式</button>
              </div>
            `
            : ''
        }
        ${deleteDiskSectionHtml}
      </div>
    `;

  const mountSettingsCardHtml = `
    <div class="winui-card" style="margin-bottom:0;">
      <div class="st-field-stack">
        <div class="st-field-head">
          <span class="st-field-title">磁盘文件路径</span>
        </div>
        <div class="st-input-group">
          <input type="text" class="winui-textbox is-mono" id="stSetMediaInput" value="${escapeDeviceHtml(draft.mediaPath)}" placeholder="输入 .vhd / .vhdx 路径" ${mediaEditDisabled ? 'disabled' : ''} />
          <button class="winui-btn" id="stSetMediaBrowseBtn" type="button" ${mediaEditDisabled ? 'disabled' : ''}>浏览</button>
        </div>
        <div id="stSetMediaInspectHost">${mediaState.text ? renderStorageInlineBannerHtml(mediaState) : ''}</div>
      </div>
      ${slotGridHtml}
    </div>
  `;

  return `
    <div class="dev-stack">
      ${settingsTabsHtml}
      ${topNoticeHtml}
      ${activeTab === 'disk' ? diskToolsCardHtml : mountSettingsCardHtml}
    </div>
  `;
}

function bindStorageSettingsEvents({
  host,
  state,
  vm,
  item,
  targetIdx,
  items,
  HOST_PHYSICAL_DISKS,
  generation,
  running,
  rerender,
  renderDashboardSummary,
  showNotice,
  runProgressFlow,
  ctx
}) {
  const draft = ensureStorageSettingsDraft(state, vm, item);
  const initSt = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running });
  const initAccess = initSt.access;
  const parentChainBroken = initSt.savedParentInsp?.severity === 'error';
  const savedParentLocked =
    initSt.savedParentInsp?.severity === 'warning' && initSt.savedParentInsp?.title === '父盘文件正被占用';
  const hasSavedParent = Boolean(String(item.parentPath || '').trim());
  const exportDisabled = !initSt.isDifferencing || !initAccess.canExport || !hasSavedParent || parentChainBroken || savedParentLocked;
  const mergeDisabled = !initSt.isDifferencing || !initAccess.canMerge || !hasSavedParent || parentChainBroken || savedParentLocked;
  const activeChainNodes =
    initSt.isDifferencing && !initSt.parentError && Array.isArray(initSt.parentInsp?.chain) && initSt.parentInsp.chain.length >= 2
      ? initSt.parentInsp.chain
      : initSt.isDifferencing && Array.isArray(initSt.savedParentInsp?.chain) && initSt.savedParentInsp.chain.length >= 2
        ? initSt.savedParentInsp.chain
        : [];
  const mergeAncestors = activeChainNodes.slice(1).map((node, idx) => ({
    depth: idx + 1,
    name: node.name || `父盘 ${idx + 1}`,
    path: node.path || node.name || ''
  }));
  if (initSt.isDifferencing && mergeAncestors.length === 0) {
    const fallbackParent = String(draft.parentPath || item.parentPath || '').trim();
    mergeAncestors.push({
      depth: 1,
      name: formatStorageFileName(fallbackParent, 'parent.vhdx'),
      path: fallbackParent
    });
  }
  const selectedMergeDepth = Math.min(
    Math.max(1, Number(draft.mergeDepth) || 1),
    Math.max(1, mergeAncestors.length)
  );
  const selectedMergeAncestor = mergeAncestors[selectedMergeDepth - 1] || mergeAncestors[0];

  const goBackToList = () => {
    state.storageMode = 'list';
    state.storageSettingsTargetId = null;
    state.storageSettingsDraft = null;
    rerender();
  };

  const syncApplyButtonState = () => {
    const applyBtn = document.getElementById('stSettingsApplyBtn') || host.querySelector('#stSettingsApplyBtn');
    if (!applyBtn) return;
    const nextSt = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running });
    applyBtn.disabled = !nextSt.canApply;
  };

  host.querySelectorAll('[data-st-settings-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const nextTab = btn.getAttribute('data-st-settings-tab');
      if (!nextTab || nextTab === draft.activeTab) return;
      draft.activeTab = nextTab === 'mount' ? 'mount' : 'disk';
      rerender();
    });
  });

  (document.getElementById('stSettingsBackBtn') || host.querySelector('#stSettingsBackBtn'))?.addEventListener('click', goBackToList);

  (document.getElementById('stSettingsApplyBtn') || host.querySelector('#stSettingsApplyBtn'))?.addEventListener('click', async () => {
    const st = computeStorageSettingsApplyState({ item, draft, items, vm, generation, running });
    if (!st.canApply) return;

    const doResize = Boolean(st.resizeDirty && st.resizeInsp?.canApply);
    const nextGb = st.resizeInsp?.parsed;
    const prevCapGb = st.resizeInsp?.curGb;
    const doConvert = Boolean(st.typeDirty);
    const toFixed = draft.targetVhdType === 'Fixed';
    const doParent = Boolean(st.parentDirty);
    const nextParent = String(draft.parentPath || '').trim();
    const doMedia = Boolean(st.mediaDirty);
    const nextMedia = String(draft.mediaPath || '').trim();
    const doSlot = Boolean(st.slotDirty);

    if (ctx.isLive && ctx.serverAdapter) {
      const btn = document.getElementById('stSettingsApplyBtn') || host.querySelector('#stSettingsApplyBtn');
      if (btn) btn.disabled = true;
      try {
        let currentItem = item;
        const resolveLatestItem = () => {
          const refreshed = ensureStorageState(state, vm, []);
          const found = refreshed.find((x) =>
            (currentItem.id && x.id === currentItem.id) ||
            (currentItem.controllerType === x.controllerType &&
              Number(currentItem.controllerNumber) === Number(x.controllerNumber) &&
              Number(currentItem.controllerLocation) === Number(x.controllerLocation))
          );
          if (found) currentItem = found;
        };
        resolveLatestItem();
        const runWithStorageSync = async (fn) => {
          const prevRef = vm.storageItems;
          await fn();
          if (vm.storageItems === prevRef) {
            await ctx.refreshVm?.(vm.id);
          }
          resolveLatestItem();
        };
        if (doResize) {
          await runWithStorageSync(() => ctx.serverAdapter.resizeVirtualDisk(vm.id, currentItem, nextGb));
        }
        if (doConvert) {
          await runWithStorageSync(() => ctx.serverAdapter.convertVirtualDiskType(vm.id, currentItem, draft.targetVhdType));
        }
        if (doParent) {
          await runWithStorageSync(() => ctx.serverAdapter.reconnectParentDisk(vm.id, currentItem, nextParent, Boolean(draft.ignoreParentId)));
        }
        if (doMedia) {
          await runWithStorageSync(() => (
            currentItem.driveType === 'DvdDrive'
              ? ctx.serverAdapter.modifyDvdMedia(vm.id, currentItem, nextMedia)
              : ctx.serverAdapter.modifyHardDrivePath(vm.id, currentItem, nextMedia)
          ));
        }
        if (doSlot) {
          await runWithStorageSync(() => ctx.serverAdapter.modifyDriveSlot(
            vm.id,
            currentItem,
            draft.controllerType,
            draft.controllerNumber,
            draft.controllerLocation
          ));
        }
        state.storageSettingsDraft = null;
        rerender();
        showNotice?.(`已应用“${currentItem.displayName}”设置`);
      } catch (err) {
        if (btn) btn.disabled = false;
        showNotice?.(err?.message || `应用“${item.displayName}”设置失败`, 'error');
      }
      return;
    }

    const commitLightweight = () => {
      if (doMedia) {
        item.path = nextMedia;
        item.lockState = undefined;
        item.lockDetail = undefined;
        item.partitionMode = undefined;
        item.shrinkFloorGb = undefined;
        if (item.driveType === 'DvdDrive') {
          item.diskType = nextMedia ? 'Virtual' : 'Empty';
          item.hasIsoMedia = Boolean(nextMedia);
          item.displayName = nextMedia ? formatStorageFileName(nextMedia, '光驱') : '光驱';
          item.sizeText = nextMedia ? item.sizeText || '4.7 GB' : '';
        } else {
          item.displayName = formatStorageFileName(nextMedia, item.displayName);
          if (!doConvert && !doParent) {
            item.vhdType = 'Dynamic';
            item.vhdFormat = '动态扩展';
            item.parentPath = '';
          }
        }
      }
      if (doParent) {
        item.parentPath = nextParent;
        item.linkedParentPath = nextParent;
        item.vhdType = 'Differencing';
        item.vhdFormat = '差异';
      }
      if (doSlot) {
        item.controllerType = draft.controllerType;
        item.controllerNumber = Number(draft.controllerNumber);
        item.controllerLocation = Number(draft.controllerLocation);
      }
    };

    const usedForceParent = Boolean(doParent && draft.ignoreParentId);

    if (doResize || doConvert) {
      const steps = [];
      if (doResize) {
        steps.push(`调整容量至 ${nextGb} GiB`);
      }
      if (doConvert) {
        steps.push(toFixed ? '转换为固定磁盘' : '转换为动态磁盘');
      }
      if (doMedia) {
        steps.push('更新文件路径');
      }
      if (doSlot) {
        steps.push('调整挂载插槽');
      }
      runProgressFlow({
        steps,
        progressStepIndex: doConvert ? steps.indexOf(toFixed ? '转换为固定磁盘' : '转换为动态磁盘') : 0,
        returnMode: 'settings',
        onComplete: () => {
          commitLightweight();
          if (doResize) {
            item.capacityText = `${nextGb} GB`;
            if (nextGb < prevCapGb && Number.isFinite(Number(item.shrinkFloorGb))) {
              item.shrinkFloorGb = Math.min(Number(item.shrinkFloorGb), nextGb);
            }
            if (normalizeVirtualDiskType(item).vhdType === 'Fixed') {
              item.sizeText = `${nextGb} GB`;
            }
          }
          if (doConvert) {
            item.vhdType = toFixed ? 'Fixed' : 'Dynamic';
            item.vhdFormat = toFixed ? '固定大小' : '动态扩展';
            if (toFixed) {
              item.sizeText = item.capacityText || item.sizeText || '128 GB';
            } else {
              const capGb = Math.max(8, Math.round((parseStorageSizeGb(item.capacityText) || 128) * 0.3));
              item.sizeText = `${capGb}.0 GB`;
            }
          }
          state.storageSettingsDraft = null;
          ensureStorageSettingsDraft(state, vm, item);
          syncVmDisksFromStorageState(state, vm);
          renderDashboardSummary?.();
          showNotice?.(`已应用“${item.displayName}”设置`);
        }
      });
      return;
    }

    commitLightweight();
    state.storageSettingsDraft = null;
    ensureStorageSettingsDraft(state, vm, item);
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.(usedForceParent ? `已忽略父盘 ID 并连接到“${formatStorageFileName(nextParent)}”` : `已应用“${item.displayName}”设置`);
  });

  host.querySelector('#stSetRecheckPhysBtn')?.addEventListener('click', async () => {
    if (ctx.isLive && ctx.serverAdapter) {
      try {
        await ctx.serverAdapter.findStalePassthroughDisks(vm.id);
        await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.('已重新校验物理直通状态');
      } catch (err) {
        showNotice?.(err?.message || '校验物理直通状态失败', 'error');
      }
      return;
    }
    const diskNum = Number(item.diskNumber);
    const matched = HOST_PHYSICAL_DISKS.find((d) => Number(d.number) === diskNum);
    if (matched && String(matched.status || '').toLowerCase() === 'online') {
      matched.status = 'Offline';
    }
    item.isPassthroughStale = false;
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.('已重新校验物理直通状态');
  });

  host.querySelector('#stSetLocateMediaBtn')?.addEventListener('click', () => {
    draft.activeTab = 'mount';
    rerender();
    requestAnimationFrame(() => host.querySelector('#stSetMediaInput')?.focus?.());
  });

  host.querySelector('#stSetDismountHostBtn')?.addEventListener('click', async () => {
    if (ctx.isLive && ctx.serverAdapter && item.path) {
      try {
        await ctx.serverAdapter.dismountVhdx(item.path);
        await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.('已卸载宿主机挂载');
      } catch (err) {
        showNotice?.(err?.message || '卸载宿主机挂载失败', 'error');
      }
      return;
    }
    item.lockState = 'none';
    item.lockDetail = '';
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.('已卸载宿主机挂载，已完成分区边界检测');
  });

  host.querySelector('#stSetRecheckDiskAccessBtn')?.addEventListener('click', () => {
    item.lockState = 'none';
    item.lockDetail = '';
    syncVmDisksFromStorageState(state, vm);
    renderDashboardSummary?.();
    rerender();
    showNotice?.('磁盘占用已解除，已完成分区边界检测');
  });

  const bindEditParentInspectControls = () => {
    const inspectEl = host.querySelector('#stSetParentInspectHost');
    inspectEl?.querySelector('[data-st-parent-force-connect]')?.addEventListener('click', (e) => {
      if (!initAccess.canEditParentPath) return;
      draft.ignoreParentId = e.currentTarget.getAttribute('data-st-parent-force-connect') === 'true';
      syncParentSection();
    });
  };

  const syncParentSection = () => {
    const inspectEl = host.querySelector('#stSetParentInspectHost');
    if (inspectEl) {
      inspectEl.innerHTML = renderParentInspectHtml(
        { parentPath: draft.parentPath, newDiskPath: item.path, ignoreParentId: draft.ignoreParentId },
        { mode: 'edit', targetPath: item.path, linkedParentPath: item.linkedParentPath }
      );
    }
    bindEditParentInspectControls();
    syncApplyButtonState();
  };

  bindEditParentInspectControls();

  host.querySelector('#stSetParentInput')?.addEventListener('input', (e) => {
    if (!initAccess.canEditParentPath) return;
    draft.parentPath = e.target.value;
    draft.ignoreParentId = false;
    syncParentSection();
  });

  host.querySelector('#stSetParentBrowseBtn')?.addEventListener('click', async () => {
    if (!initAccess.canEditParentPath) return;
    if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
      const picked = await ctx.openHostFsPicker({
        title: '选择父级虚拟磁盘文件',
        mode: 'file',
        ext: '.vhdx,.vhd',
        initialPath: draft.parentPath || item.path || ''
      });
      if (picked) {
        draft.parentPath = picked;
        draft.ignoreParentId = false;
        rerender();
      }
      return;
    }
    const candidates = [
      'D:\\Hyper-V\\Base\\Win11_24H2_Base.vhdx',
      ...ST_PARENT_DISK_SCENARIOS.map((s) => s.path)
    ];
    const curIdx = candidates.findIndex((p) => p.toLowerCase() === String(draft.parentPath || '').trim().toLowerCase());
    draft.parentPath = candidates[(curIdx + 1) % candidates.length];
    draft.ignoreParentId = false;
    rerender();
  });

  host.querySelector('#stSetExportToggleBtn')?.addEventListener('click', () => {
    if (exportDisabled) return;
    draft.exportOpen = !draft.exportOpen;
    if (draft.exportOpen) {
      draft.mergeConfirm = false;
    }
    rerender();
  });

  host.querySelector('#stSetExportPathInput')?.addEventListener('input', (e) => {
    draft.exportPath = e.target.value;
    const confirmBtn = host.querySelector('#stSetExportConfirmBtn');
    if (confirmBtn) {
      confirmBtn.disabled = !/\.(vhdx?|vhd)$/i.test(String(draft.exportPath || '').trim());
    }
  });

  host.querySelector('#stSetExportBrowseBtn')?.addEventListener('click', async () => {
    if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
      const picked = await ctx.openHostFsPicker({
        title: '选择导出目标虚拟磁盘路径',
        mode: 'saveFile',
        ext: '.vhdx,.vhd',
        initialPath: draft.exportPath || item.path || '',
        defaultFileName: formatStorageFileName(item.path, 'exported_full.vhdx')
      });
      if (picked) {
        draft.exportPath = picked;
        rerender();
      }
      return;
    }
    const candidates = [
      'D:\\Hyper-V\\Virtual Hard Disks\\win11_dev_full.vhdx',
      'D:\\Hyper-V\\Exports\\Win11_24H2_Standalone.vhdx',
      'E:\\Archive\\win11_exported.vhdx'
    ];
    const curIdx = candidates.findIndex((p) => p.toLowerCase() === String(draft.exportPath || '').trim().toLowerCase());
    draft.exportPath = candidates[(curIdx + 1) % candidates.length];
    rerender();
  });

  host.querySelector('#stSetExportCancelBtn')?.addEventListener('click', () => {
    draft.exportOpen = false;
    rerender();
  });

  host.querySelector('#stSetExportConfirmBtn')?.addEventListener('click', async () => {
    if (exportDisabled) return;
    const outPath = String(draft.exportPath || '').trim();
    if (!/\.(vhdx?|vhd)$/i.test(outPath)) return;
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: ['导出差异磁盘为独立虚拟磁盘'], activeIdx: 0, pct: 0, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.exportDifferencingDisk(vm.id, item, outPath, (evs) => {
          const last = evs?.[evs.length - 1]?.arguments?.[0];
          const pctVal = Number(last?.Item2 ?? last?.item2 ?? last?.Percent);
          if (Number.isFinite(pctVal)) {
            state.storageProgress.pct = pctVal;
            rerender();
          }
        });
        draft.exportOpen = false;
        state.storageMode = 'settings';
        rerender();
        showNotice?.(`已导出虚拟磁盘：${outPath}`);
      } catch (err) {
        state.storageMode = 'settings';
        rerender();
        showNotice?.(err?.message || '导出差异磁盘失败', 'error');
      }
      return;
    }
    const outName = formatStorageFileName(outPath, 'exported_full.vhdx');
    runProgressFlow({
      steps: [
        '检查差异磁盘链',
        '导出虚拟磁盘',
        '校验导出文件'
      ],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        draft.exportOpen = false;
        showNotice?.(`已导出虚拟磁盘：${outPath}`);
      }
    });
  });

  host.querySelectorAll('[data-st-merge-depth]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (mergeDisabled) return;
      draft.mergeDepth = Math.max(1, Number(btn.getAttribute('data-st-merge-depth')) || 1);
      rerender();
    });
  });

  host.querySelector('#stSetMergeBtn')?.addEventListener('click', () => {
    if (mergeDisabled) return;
    draft.mergeConfirm = !draft.mergeConfirm;
    if (draft.mergeConfirm) {
      draft.exportOpen = false;
    }
    rerender();
  });

  host.querySelector('#stSetMergeCancelBtn')?.addEventListener('click', () => {
    draft.mergeConfirm = false;
    rerender();
  });

  host.querySelector('#stSetMergeConfirmBtn')?.addEventListener('click', async () => {
    if (mergeDisabled) return;
    const targetAnc = selectedMergeAncestor;
    const targetName = targetAnc?.name || 'parent.vhdx';
    const targetPath = targetAnc?.path || item.parentPath || '';
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: ['合并差异磁盘并更新挂载'], activeIdx: 0, pct: 0, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.mergeDifferencingDisk(vm.id, item, targetPath, (evs) => {
          const last = evs?.[evs.length - 1]?.arguments?.[0];
          const pctVal = Number(last?.Item2 ?? last?.item2 ?? last?.Percent);
          if (Number.isFinite(pctVal)) {
            state.storageProgress.pct = pctVal;
            rerender();
          }
        });
        await ctx.refreshVm?.(vm.id);
        state.storageSettingsDraft = null;
        state.storageMode = 'settings';
        rerender();
        showNotice?.(`已合并至“${targetName}”`);
      } catch (err) {
        state.storageMode = 'settings';
        rerender();
        showNotice?.(err?.message || '合并差异磁盘失败', 'error');
      }
      return;
    }
    const mergedToRoot = selectedMergeDepth >= mergeAncestors.length;
    const nextParentAnc = !mergedToRoot ? mergeAncestors[selectedMergeDepth] : null;
    runProgressFlow({
      steps: [
        '检查差异磁盘链',
        '合并差异磁盘',
        '切换磁盘挂载路径',
        '清理已合并的差异磁盘'
      ],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        const diffGb = parseStorageSizeGb(item.sizeText) || 4;
        const mergedGb = Math.min(parseStorageSizeGb(item.capacityText) || 128, Math.max(24, Math.round((diffGb + 22.4) * 10) / 10));
        if (targetPath) {
          item.path = targetPath;
          item.displayName = formatStorageFileName(targetPath, targetName);
        }
        item.lockState = undefined;
        item.lockDetail = undefined;
        if (mergedToRoot || !nextParentAnc?.path) {
          item.vhdType = 'Dynamic';
          item.vhdFormat = '动态扩展';
          item.parentPath = '';
          item.linkedParentPath = '';
        } else {
          item.vhdType = 'Differencing';
          item.vhdFormat = '差异';
          item.parentPath = nextParentAnc.path;
          item.linkedParentPath = nextParentAnc.path;
        }
        item.sizeText = `${mergedGb} GB`;
        state.storageSettingsDraft = null;
        ensureStorageSettingsDraft(state, vm, item);
        syncVmDisksFromStorageState(state, vm);
        renderDashboardSummary?.();
        showNotice?.(`已合并至“${targetName}”，已清理原差异磁盘并切换挂载路径`);
      }
    });
  });

  const resizeInput = host.querySelector('#stSetResizeInput');
  const resizeSlider = host.querySelector('#stSetResizeSlider');
  const resizeTip = host.querySelector('#stSetResizeTooltip');
  const resizeInspectEl = host.querySelector('#stSetResizeInspectHost');

  const syncResizeReadout = (gbVal, syncInputText = true) => {
    const validNum = Number.isFinite(gbVal) && gbVal >= 1;
    if (syncInputText && resizeInput && validNum) {
      const text = String(gbVal);
      resizeInput.value = text;
      resizeInput.style.width = `${Math.max(2, text.length + 0.5)}ch`;
    }
    const insp = inspectStorageResizeState({ item, targetGbText: draft.resizeGb, running, vm, items, access: initAccess });
    const safeNum = validNum ? gbVal : insp.curGb;
    const equiv = validNum ? formatCapacityEquiv(safeNum) : '';
    if (resizeTip) resizeTip.textContent = validNum ? `${safeNum} GiB${equiv}` : '请输入有效容量';
    if (resizeSlider && validNum) {
      const pos = getCapacityStopPos(safeNum);
      resizeSlider.style.setProperty('--energy-ratio', (pos / Math.max(1, ST_CAPACITY_STOPS.length - 1)).toFixed(4));
      resizeSlider.setAttribute('aria-valuenow', String(Math.round(pos)));
    }
    if (resizeInspectEl) {
      resizeInspectEl.innerHTML = insp.text
        ? renderStorageInlineBannerHtml({ severity: insp.severity || 'info', text: insp.text })
        : '';
    }
    syncApplyButtonState();
  };

  bindSteppedEnergySlider(resizeSlider, {
    count: ST_CAPACITY_STOPS.length,
    onStep: (idx) => {
      if (initSt.resizeInsp?.sliderDisabled) return;
      const nextGb = ST_CAPACITY_STOPS[idx];
      draft.resizeGb = String(nextGb);
      syncResizeReadout(nextGb, true);
    }
  });

  resizeInput?.addEventListener('input', (e) => {
    if (initSt.resizeInsp?.sliderDisabled) return;
    draft.resizeGb = e.target.value;
    resizeInput.style.width = `${Math.max(2, String(e.target.value || '0').length + 0.5)}ch`;
    const parsed = /^\d+$/.test(String(e.target.value || '').trim()) ? Number.parseInt(String(e.target.value || '').trim(), 10) : NaN;
    syncResizeReadout(parsed, false);
  });

  host.querySelector('#stSetCompactBtn')?.addEventListener('click', async () => {
    if (!initAccess.canCompact || normalizeVirtualDiskType(item).vhdType === 'Fixed') return;
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: ['压缩虚拟磁盘以回收空间'], activeIdx: 0, pct: null, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.compactDisk(vm.id, item);
        await ctx.refreshVm?.(vm.id);
        state.storageSettingsDraft = null;
        state.storageMode = 'settings';
        rerender();
        showNotice?.(`“${item.displayName}”压缩完成`);
      } catch (err) {
        state.storageMode = 'settings';
        rerender();
        showNotice?.(err?.message || '压缩虚拟磁盘失败', 'error');
      }
      return;
    }
    const isAlreadyAttached = initAccess.kind === 'host-mounted';
    runProgressFlow({
      steps: isAlreadyAttached
        ? ['检测宿主机已挂载卷', '原地执行文件系统感知压缩']
        : ['检查磁盘', '回收容量'],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        const curFileGb = parseStorageSizeGb(item.sizeText);
        if (curFileGb && curFileGb >= 2) {
          const nextFileGb = Math.max(1, Math.round(curFileGb * 0.86 * 10) / 10);
          item.sizeText = `${nextFileGb} GB`;
        }
        syncVmDisksFromStorageState(state, vm);
        renderDashboardSummary?.();
        showNotice?.(isAlreadyAttached ? `“${item.displayName}”原地压缩完成（已保留宿主机挂载）` : `“${item.displayName}”压缩完成`);
      }
    });
  });

  host.querySelectorAll('[data-st-set-vhdtype]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (btn.disabled || !initAccess.canChangeType) return;
      draft.targetVhdType = btn.getAttribute('data-st-set-vhdtype') || 'Dynamic';
      rerender();
    });
  });

  host.querySelector('#stSetUpgradeVhdxBtn')?.addEventListener('click', async () => {
    if (!initAccess.canUpgradeVhdx || !/\.vhd$/i.test(item.path || '') || normalizeVirtualDiskType(item).vhdType === 'Differencing') return;
    if (ctx.isLive && ctx.serverAdapter) {
      state.storageMode = 'progress';
      state.storageProgress = { steps: ['升级 VHD 容器至 VHDX'], activeIdx: 0, pct: 0, progressStepIndex: 0, returnMode: 'settings', done: false };
      rerender();
      try {
        await ctx.serverAdapter.upgradeVhdToVhdx(vm.id, item, (evs) => {
          const last = evs?.[evs.length - 1]?.arguments?.[0];
          if (Number.isFinite(Number(last))) {
            state.storageProgress.pct = Number(last);
            rerender();
          }
        });
        await ctx.refreshVm?.(vm.id);
        state.storageSettingsDraft = null;
        state.storageMode = 'settings';
        rerender();
        showNotice?.('已升级为 VHDX 格式');
      } catch (err) {
        state.storageMode = 'settings';
        rerender();
        showNotice?.(err?.message || '升级 VHDX 失败', 'error');
      }
      return;
    }
    runProgressFlow({
      steps: ['创建目标 VHDX 容器', '复制扇区并切换到新容器'],
      progressStepIndex: 1,
      returnMode: 'settings',
      onComplete: () => {
        item.path = String(item.path || '').replace(/\.vhd$/i, '.vhdx');
        item.displayName = formatStorageFileName(item.path, String(item.displayName || '').replace(/\.vhd$/i, '.vhdx'));
        draft.mediaPath = item.path;
        syncVmDisksFromStorageState(state, vm);
        renderDashboardSummary?.();
        showNotice?.(`已升级为 VHDX 格式：${item.displayName}`);
      }
    });
  });

  const syncMediaSection = () => {
    const mState = inspectSettingsMediaPathState(item, draft.mediaPath);
    const mInspect = host.querySelector('#stSetMediaInspectHost');
    if (mInspect) {
      mInspect.innerHTML = mState.text ? renderStorageInlineBannerHtml(mState) : '';
    }
    syncApplyButtonState();
  };

  host.querySelector('#stSetMediaInput')?.addEventListener('input', (e) => {
    if (!initAccess.canEditMedia) return;
    draft.mediaPath = e.target.value;
    syncMediaSection();
  });

  host.querySelector('#stSetMediaBrowseBtn')?.addEventListener('click', async () => {
    if (!initAccess.canEditMedia) return;
    const isDvd = item.driveType === 'DvdDrive';
    if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
      const picked = await ctx.openHostFsPicker({
        title: isDvd ? '选择宿主机 ISO 光盘映像' : '选择宿主机虚拟硬盘文件',
        mode: 'file',
        ext: isDvd ? '.iso' : '.vhdx,.vhd',
        initialPath: draft.mediaPath || item.path || ''
      });
      if (picked) {
        draft.mediaPath = picked;
        rerender();
      }
      return;
    }
    const candidates = isDvd
      ? ['D:\\ISO\\Win11_24H2_ARM64.iso', 'D:\\Hyper-V\\ISO\\Qualcomm_GPU.iso', '']
      : [
          'D:\\Hyper-V\\Virtual Hard Disks\\system_updated.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\full_partition_nospace.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\wsl_ubuntu_ext4.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\host_mounted_data.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\shared_locked_vm.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\missing_disk.vhdx'
        ];
    const curIdx = candidates.findIndex((c) => c.toLowerCase() === String(draft.mediaPath || '').trim().toLowerCase());
    draft.mediaPath = candidates[(curIdx + 1) % candidates.length];
    rerender();
  });

  host.querySelector('#stSetClearMediaBtn')?.addEventListener('click', () => {
    if (!initAccess.canEditMedia) return;
    draft.mediaPath = '';
    rerender();
  });

  host.querySelectorAll('[data-st-set-ctrl-type]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (btn.disabled || initSt.slotDisabled) return;
      draft.controllerType = btn.getAttribute('data-st-set-ctrl-type') || 'SCSI';
      rerender();
    });
  });

  host.querySelector('#stSetCtrlNumberSelect')?.addEventListener('change', (e) => {
    if (initSt.slotDisabled) return;
    draft.controllerNumber = Number(e.target.value);
    rerender();
  });

  host.querySelector('#stSetCtrlLocationSelect')?.addEventListener('change', (e) => {
    if (initSt.slotDisabled) return;
    draft.controllerLocation = Number(e.target.value);
    rerender();
  });

  host.querySelector('#stSetDeleteToggleBtn')?.addEventListener('click', () => {
    if (!initAccess.canDeleteFile) return;
    const modal = document.getElementById('stDeleteConfirmModal');
    const titleEl = document.getElementById('stDeleteConfirmTitle');
    const descEl = document.getElementById('stDeleteConfirmDesc');
    const pathEl = document.getElementById('stDeleteConfirmPath');
    const cancelBtn = document.getElementById('stDeleteConfirmCancelBtn');
    const okBtn = document.getElementById('stDeleteConfirmOkBtn');
    const isDvdItem = item.driveType === 'DvdDrive';
    const pathText = initSt.meta?.pathText || item.path || '';
    const executeDelete = async () => {
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          await ctx.serverAdapter.deleteAttachedMediaFile(vm.id, item);
          await ctx.refreshVm?.(vm.id);
          goBackToList();
          showNotice?.(isDvdItem ? '已彻底删除 ISO 文件' : '已彻底删除磁盘文件');
        } catch (err) {
          showNotice?.(err?.message || '删除磁盘文件失败', 'error');
        }
        return;
      }
      const removed = items.splice(targetIdx, 1)[0];
      syncVmDisksFromStorageState(state, vm);
      renderDashboardSummary?.();
      goBackToList();
      const removedPath = removed?.path || removed?.displayName || '';
      showNotice?.(
        removed?.driveType === 'DvdDrive'
          ? `已彻底删除 ISO 文件：${removedPath}`
          : `已彻底删除磁盘文件：${removedPath}`
      );
    };
    if (!modal || !cancelBtn || !okBtn) {
      executeDelete();
      return;
    }
    if (titleEl) {
      titleEl.textContent = isDvdItem
        ? '确认彻底删除 ISO 文件'
        : initSt.isDifferencing
          ? '确认彻底删除差异磁盘文件'
          : '确认彻底删除磁盘文件';
    }
    if (descEl) {
      descEl.textContent = isDvdItem
        ? '确定要从宿主机永久删除该 ISO 文件吗？此操作不可撤销。'
        : initSt.isDifferencing
          ? '确定要从宿主机永久删除该差异磁盘文件吗？此操作不可撤销。'
          : '确定要从宿主机永久删除该虚拟磁盘文件吗？此操作不可撤销。';
    }
    if (pathEl) {
      pathEl.textContent = pathText || '未知路径';
      pathEl.hidden = !pathText;
    }
    const closeModal = () => {
      modal.hidden = true;
      cancelBtn.onclick = null;
      okBtn.onclick = null;
      modal.onclick = null;
      document.removeEventListener('keydown', onKeyDown);
    };
    const onKeyDown = (ev) => {
      if (ev.key === 'Escape') closeModal();
    };
    cancelBtn.onclick = closeModal;
    modal.onclick = (ev) => {
      if (ev.target === modal) closeModal();
    };
    okBtn.onclick = () => {
      closeModal();
      executeDelete();
    };
    document.addEventListener('keydown', onKeyDown);
    modal.hidden = false;
  });
}

export function renderStorageWorkbench(host, ctx) {
  const {
    state,
    vm,
    HOST_PHYSICAL_DISKS = [],
    HOST_OPTICAL_DRIVES = [],
    INITIAL_STORAGE_ITEMS = [],
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    renderDashboardSummary,
    showNotice,
    onLayoutNeeded,
    bindHostControls
  } = ctx;

  const rerender = () => {
    if (!ctx.isLive) syncVmDisksFromStorageState(state, vm);
    renderStorageWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  const items = ensureStorageState(state, vm, INITIAL_STORAGE_ITEMS);
  if (ctx.isLive && state.storageForm) {
    const f = state.storageForm;
    const liveDir = String(ctx.defaultVhdPath || '').replace(/[\\/]+$/, '');
    if (f.isoSourceDir === 'C:\\Drivers\\Qualcomm_GPU') {
      f.isoSourceDir = '';
      if (!f.isoOutputCustom) {
        f.isoVolumeLabel = 'NewISO';
        f.isoOutputPath = liveDir ? `${liveDir}\\NewISO.iso` : '';
      }
    }
    if (String(f.filePath || '').startsWith('D:\\Hyper-V\\')) f.filePath = '';
    if (String(f.existingFilePath || '').startsWith('D:\\Hyper-V\\')) f.existingFilePath = '';
    if (liveDir && f.defaultVhdDir !== liveDir) {
      f.defaultVhdDir = liveDir;
      if (!f.newDiskPath || String(f.newDiskPath).startsWith('D:\\Hyper-V\\')) {
        f.newDiskPath = `${liveDir}\\new_disk.vhdx`;
      }
      if (!f.isoOutputCustom && (!f.isoOutputPath || String(f.isoOutputPath).startsWith('D:\\Hyper-V\\'))) {
        syncIsoOutputFromVolume(f);
      }
    }
  }
  if (ctx.isLive) {
    const prevExpanded = new Map(((state.storageItemsByVm || {})[vm.id] || []).map((x) => [x.id, Boolean(x.expanded)]));
    (state.storageItemsByVm ||= {})[vm.id] = (Array.isArray(vm.storageItems) ? vm.storageItems : []).map((st) => ({
      ...st,
      expanded: prevExpanded.get(st.id) || false
    }));
  }
  if (vm.id === 'vm-test') state.storageItems = items;
  if (!ctx.isLive) syncVmDisksFromStorageState(state, vm);
  ctx.setPageTabsTrailingAction?.('', null);
  const generation = Number(vm.generation) === 1 ? 1 : 2;
  const running = Boolean(vm.running);

  const clearTimer = () => {
    if (state.storageTaskTimer) {
      clearTimeout(state.storageTaskTimer);
      state.storageTaskTimer = null;
    }
  };

  const runProgressFlow = ({ steps, progressStepIndex = -1, returnMode = 'list', onComplete }) => {
    clearTimer();
    state.storageMode = 'progress';
    state.storageProgress = {
      steps,
      activeIdx: 0,
      pct: progressStepIndex === 0 ? 0 : null,
      progressStepIndex,
      returnMode,
      done: false
    };
    rerender();

    const advance = () => {
      const p = state.storageProgress;
      if (!p || state.storageMode !== 'progress') return;
      if (p.activeIdx === p.progressStepIndex) {
        const nextPct = Math.min(100, (p.pct ?? 0) + 12);
        p.pct = nextPct;
        const pctEl = host.querySelector('.dev-task-pct');
        const fillEl = host.querySelector('.dev-task-progress-fill');
        if (pctEl && fillEl && nextPct < 100) {
          pctEl.textContent = `${nextPct}%`;
          fillEl.style.width = `${nextPct}%`;
          state.storageTaskTimer = setTimeout(advance, 90);
          return;
        }
        if (nextPct >= 100) {
          p.pct = null;
          p.activeIdx += 1;
        } else {
          state.storageTaskTimer = setTimeout(advance, 90);
          return;
        }
      } else {
        p.activeIdx += 1;
      }

      if (p.activeIdx >= p.steps.length) {
        const hasProblem = Boolean(p.error || p.failed);
        p.done = true;
        clearTimer();
        onComplete?.();
        if (!hasProblem) {
          const nextMode = p.returnMode === 'settings' && state.storageSettingsTargetId ? 'settings' : 'list';
          state.storageMode = nextMode;
          state.storageProgress = null;
          renderDashboardSummary?.();
        }
        rerender();
        return;
      }
      if (p.activeIdx === p.progressStepIndex) p.pct = 0;
      rerender();
      state.storageTaskTimer = setTimeout(advance, p.activeIdx === p.progressStepIndex ? 90 : 380);
    };

    state.storageTaskTimer = setTimeout(advance, pInitialDelay(progressStepIndex));
  };

  function pInitialDelay(progressIdx) {
    return progressIdx === 0 ? 90 : 380;
  }

  // =========================================================================
  // View 3: 异步任务进度视图（打包 ISO / 磁盘维护与转换 — 复用 .dev-task-list）
  // =========================================================================
  if (state.storageMode === 'progress' && state.storageProgress) {
    const p = state.storageProgress;
    const rowsHtml = p.steps
      .map((label, idx) => {
        const done = p.done || idx < p.activeIdx;
        const active = !p.done && idx === p.activeIdx;
        const iconHtml = done
          ? '<span class="fi" style="font-size:18px;color:#3CCB5F;">&#xEC61;</span>'
          : active
            ? '<span class="dev-spinner" aria-hidden="true"></span>'
            : '<span class="fi" style="font-size:17px;color:var(--TextFillColorTertiaryBrush);">&#xEA3A;</span>';
        const showPct = active && Number.isFinite(p.pct);
        const clamped = showPct ? Math.min(100, Math.max(0, Math.round(p.pct))) : 0;
        return `
          <div class="dev-task-row ${active ? 'is-active' : done ? 'is-done' : 'is-pending'}">
            <div class="dev-task-icon">${iconHtml}</div>
            <div style="font-size:14.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);min-width:0;">${escapeDeviceHtml(label)}</div>
            ${showPct ? `<span class="dev-task-pct">${clamped}%</span>` : ''}
            ${showPct ? `<div class="dev-task-progress"><div class="dev-task-progress-fill" style="width:${clamped}%;"></div></div>` : ''}
          </div>
        `;
      })
      .join('');

    if (p.done) {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="stProgressDoneBtn" type="button">返回</button>`,
        null
      );
    } else {
      ctx.setPageTabsTrailingAction?.('', null);
    }

    host.innerHTML = `
      <div class="dev-stack">
        <div class="dev-task-list">${rowsHtml}</div>
      </div>
    `;

    (document.getElementById('stProgressDoneBtn') || host.querySelector('#stProgressDoneBtn'))?.addEventListener('click', () => {
      const nextMode = p.returnMode === 'settings' && state.storageSettingsTargetId ? 'settings' : 'list';
      state.storageMode = nextMode;
      state.storageProgress = null;
      renderDashboardSummary?.();
      rerender();
    });
    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 4: 存储设备设置子页（齿轮按钮进入：容量编辑 / 差异链修复 / 类型转换 / 插槽 / 删除）
  // =========================================================================
  if (state.storageMode === 'settings') {
    let targetIdx = items.findIndex((x) => x.id === state.storageSettingsTargetId);
    if (targetIdx < 0 && state.storageSettingsTargetId === '__auto__') {
      targetIdx = items.findIndex((x) => x.driveType === 'HardDisk' && x.diskType !== 'Physical');
      if (targetIdx < 0) targetIdx = 0;
      if (items[targetIdx]) state.storageSettingsTargetId = items[targetIdx].id;
    }
    const targetItem = targetIdx >= 0 ? items[targetIdx] : null;
    if (!targetItem) {
      state.storageMode = 'list';
      state.storageSettingsTargetId = null;
      state.storageSettingsDraft = null;
      rerender();
      return;
    }

    host.innerHTML = renderStorageSettingsSubpageHtml({
      state,
      vm,
      item: targetItem,
      items,
      generation,
      running,
      renderSettingLabelHtml,
      setPageTabsTrailingAction: ctx.setPageTabsTrailingAction
    });

    bindStorageSettingsEvents({
      host,
      state,
      vm,
      item: targetItem,
      targetIdx,
      items,
      HOST_PHYSICAL_DISKS,
      generation,
      running,
      rerender,
      renderDashboardSummary,
      showNotice,
      runProgressFlow,
      ctx
    });

    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 2: 添加存储（5 套候选布局统一切换与交互绑定）
  // =========================================================================
  if (state.storageMode === 'add') {
    const f = state.storageForm;
    const variant = state.storageAddVariant || 'pivot-2x3';
    const intent = state.storageAddIntent || 'existing';
    const effectiveDriveType =
      intent === 'new-iso'
        ? 'DvdDrive'
        : intent === 'new-disk'
          ? 'HardDisk'
          : intent === 'physical'
            ? (generation === 1 && f.physicalKind === 'optical' ? 'DvdDrive' : 'HardDisk')
            : f.driveType || 'HardDisk';

    const slotMeta = ensureSelectedStorageSlot(f, generation, running, effectiveDriveType, items);
    const bestSlot = planBestStorageSlot(generation, running, effectiveDriveType, items);
    const activeSlot = f.autoLocation
      ? bestSlot
      : slotMeta.locs.includes(Number(f.location))
        ? { controllerType: f.controllerType, controllerNumber: Number(f.controllerNumber), location: Number(f.location) }
        : null;

    const confirmDisabled = isAddStorageConfirmDisabled({ intent, effectiveDriveType, generation, running, f, activeSlot });
    const addActionBtnsHtml = `<button class="winui-btn" id="stAddCancelBtn" type="button">返回</button><button class="winui-btn accent" id="stAddConfirmBtn" type="button" ${confirmDisabled ? 'disabled' : ''}>添加</button>`;

    host.innerHTML = renderStorageAddLayoutHtml({
      state,
      variant,
      f,
      intent,
      effectiveDriveType,
      slotMeta,
      activeSlot,
      generation,
      running,
      items,
      HOST_PHYSICAL_DISKS,
      HOST_OPTICAL_DRIVES,
      renderSettingLabelHtml,
      addActionBtnsHtml,
      setPageTabsTrailingAction: ctx.setPageTabsTrailingAction
    });

    const syncConfirmButtonState = () => {
      const btn = document.getElementById('stAddConfirmBtn');
      if (!btn) return;
      btn.disabled = isAddStorageConfirmDisabled({ intent, effectiveDriveType, generation, running, f, activeSlot });
    };

    const syncExistingInspectHost = () => {
      const box = host.querySelector('#stExistingInspectHost');
      if (!box) return;
      const st = inspectExistingPathState(f, effectiveDriveType);
      box.innerHTML = st ? renderStorageInlineBannerHtml(st) : '';
    };

    const syncNewDiskInspectHosts = () => {
      const pBox = host.querySelector('#stNewDiskPathInspectHost');
      if (pBox) {
        const st = inspectNewDiskPathState(f);
        pBox.innerHTML = st ? renderStorageInlineBannerHtml(st) : '';
      }
      const cBox = host.querySelector('#stNewDiskCapInspectHost');
      if (cBox) {
        const cst = inspectNewDiskCapState(f);
        cBox.innerHTML = cst
          ? renderStorageInlineBannerHtml({
              severity: cst.severity,
              text: cst.text,
              actionHtml: cst.fixVhdx
                ? '<button class="winui-btn st-pinspect-fix-btn" type="button" id="stCapFixVhdxBtn">改存 .vhdx</button>'
                : ''
            })
          : '';
        cBox.querySelector('#stCapFixVhdxBtn')?.addEventListener('click', () => {
          const curSave = getStorageAddNewDiskPath(f);
          f.newDiskPath = /\.vhd$/i.test(curSave) ? curSave.replace(/\.vhd$/i, '.vhdx') : `${curSave}.vhdx`;
          const saveInp = host.querySelector('#stNewDiskPathInput');
          if (saveInp) saveInp.value = f.newDiskPath;
          syncNewDiskInspectHosts();
          syncConfirmButtonState();
          showNotice?.('已将保存路径改为 .vhdx');
        });
      }
    };

    const syncNewIsoInspectHost = () => {
      const box = host.querySelector('#stNewIsoInspectHost');
      if (!box) return;
      const st = inspectNewIsoOutputState(f);
      box.innerHTML = st ? renderStorageInlineBannerHtml(st) : '';
    };

    const goBackToList = () => {
      state.storageMode = 'list';
      rerender();
    };

    host.querySelectorAll('[data-st-matrix-drive]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextDrive = btn.getAttribute('data-st-matrix-drive') || 'HardDisk';
        const curMatrix = deriveMatrixFromState(state, f);
        applyMatrixSelection(state, f, nextDrive, curMatrix.sourceMode);
        rerender();
      });
    });

    host.querySelectorAll('[data-st-matrix-source]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextSource = btn.getAttribute('data-st-matrix-source') || 'existing';
        const curMatrix = deriveMatrixFromState(state, f);
        applyMatrixSelection(state, f, curMatrix.driveType, nextSource);
        rerender();
      });
    });

    host.querySelector('#stSwitchToVirtualDvdBtn')?.addEventListener('click', () => {
      applyMatrixSelection(state, f, 'DvdDrive', 'existing');
      rerender();
    });

    host.querySelector('#stExistingPathInput')?.addEventListener('input', (e) => {
      if (effectiveDriveType === 'HardDisk') f.existingFilePath = e.target.value;
      else f.isoPath = e.target.value;
      syncExistingInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stExistingBrowseBtn')?.addEventListener('click', async () => {
      if (effectiveDriveType === 'HardDisk') {
        if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
          const picked = await ctx.openHostFsPicker({
            title: '选择宿主机现有虚拟硬盘 (.vhdx / .vhd)',
            mode: 'file',
            ext: '.vhdx,.vhd',
            initialPath: getStorageAddExistingDiskPath(f) || ctx.defaultVhdPath || ''
          });
          if (picked) {
            f.existingFilePath = picked;
            rerender();
          }
          return;
        }
        const candidates = [
          'D:\\Hyper-V\\Virtual Hard Disks\\extra_disk.vhdx',
          'D:\\Hyper-V\\Virtual Hard Disks\\ubuntu_data.vhdx'
        ];
        const cur = getStorageAddExistingDiskPath(f);
        f.existingFilePath = candidates.find((c) => c !== cur) || candidates[0];
      } else {
        if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
          const picked = await ctx.openHostFsPicker({
            title: '选择宿主机 ISO 光盘映像 (.iso)',
            mode: 'file',
            ext: '.iso',
            initialPath: f.isoPath || ctx.defaultVhdPath || ''
          });
          if (picked) {
            f.isoPath = picked;
            rerender();
          }
          return;
        }
        const isoCandidates = [
          'D:\\ISO\\Win11_24H2_ARM64.iso',
          'D:\\ISO\\ubuntu-24.04.1-live-server-arm64.iso'
        ];
        f.isoPath = isoCandidates.find((c) => c !== f.isoPath) || isoCandidates[0];
      }
      rerender();
    });

    const bindParentInspectControls = () => {
      const inspectHost = host.querySelector('#stParentInspectHost');
      if (!inspectHost) return;
      inspectHost.querySelector('[data-st-parent-fix-ext]')?.addEventListener('click', (e) => {
        const nextExt = e.currentTarget.getAttribute('data-st-parent-fix-ext') || '.vhdx';
        const curSave = getStorageAddNewDiskPath(f);
        f.newDiskPath = /\.(vhdx?|vhd)$/i.test(curSave) ? curSave.replace(/\.(vhdx?|vhd)$/i, nextExt) : `${curSave}${nextExt}`;
        const saveInp = host.querySelector('#stNewDiskPathInput');
        if (saveInp) saveInp.value = f.newDiskPath;
        inspectHost.innerHTML = renderParentInspectHtml(f);
        bindParentInspectControls();
        syncNewDiskInspectHosts();
        syncConfirmButtonState();
        showNotice?.(`已将保存路径后缀对齐为 ${nextExt}`);
      });
    };

    const syncParentInspectHost = () => {
      const inspectHost = host.querySelector('#stParentInspectHost');
      if (!inspectHost) return;
      inspectHost.innerHTML = renderParentInspectHtml(f);
      bindParentInspectControls();
    };

    host.querySelector('#stNewDiskPathInput')?.addEventListener('input', (e) => {
      f.newDiskPath = e.target.value;
      syncNewDiskInspectHosts();
      syncParentInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stNewDiskBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: '选择新建虚拟硬盘保存路径',
          mode: 'saveFile',
          ext: '.vhdx,.vhd',
          initialPath: getStorageAddNewDiskPath(f) || ctx.defaultVhdPath || '',
          defaultFileName: `${vm.name || 'vm'}_disk_${items.length + 1}.vhdx`
        });
        if (picked) {
          f.newDiskPath = picked;
          rerender();
        }
        return;
      }
      f.newDiskPath = `D:\\Hyper-V\\Virtual Hard Disks\\disk_${items.length + 1}.vhdx`;
      rerender();
    });
    host.querySelectorAll('[data-st-vhdtype]').forEach((btn) => {
      btn.addEventListener('click', () => {
        f.vhdType = btn.getAttribute('data-st-vhdtype') || 'Dynamic';
        rerender();
      });
    });
    host.querySelector('#stParentDiskInput')?.addEventListener('input', (e) => {
      f.parentPath = e.target.value;
      syncParentInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stParentBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: '选择父级虚拟磁盘文件',
          mode: 'file',
          ext: '.vhdx,.vhd',
          initialPath: f.parentPath || ctx.defaultVhdPath || ''
        });
        if (picked) {
          f.parentPath = picked;
          rerender();
        }
        return;
      }
      const paths = ST_PARENT_DISK_SCENARIOS.map((s) => s.path);
      const curIdx = paths.findIndex((p) => p.toLowerCase() === String(f.parentPath || '').trim().toLowerCase());
      f.parentPath = paths[(curIdx + 1) % paths.length];
      rerender();
    });
    bindParentInspectControls();
    const capInput = host.querySelector('#stNewDiskSizeInput');
    const capSlider = host.querySelector('#stCapacitySlider');
    const capTip = host.querySelector('#stCapacityTooltip');
    const syncCapReadout = (gbNum, syncInputText = true) => {
      const valid = Number.isFinite(gbNum) && gbNum >= 1;
      if (syncInputText && capInput && valid) {
        const text = String(gbNum);
        capInput.value = text;
        capInput.style.width = `${Math.max(2, text.length + 0.5)}ch`;
      }
      const safeNum = valid ? gbNum : 128;
      const equiv = valid ? formatCapacityEquiv(safeNum) : '';
      if (capTip) capTip.textContent = valid ? `${safeNum} GiB${equiv}` : '请输入有效容量';
      if (capSlider && valid) {
        const pos = getCapacityStopPos(safeNum);
        capSlider.style.setProperty('--energy-ratio', (pos / Math.max(1, ST_CAPACITY_STOPS.length - 1)).toFixed(4));
        capSlider.setAttribute('aria-valuenow', String(Math.round(pos)));
      }
    };

    bindSteppedEnergySlider(capSlider, {
      count: ST_CAPACITY_STOPS.length,
      onStep: (idx) => {
        const nextGb = ST_CAPACITY_STOPS[idx];
        f.sizeGb = String(nextGb);
        syncCapReadout(nextGb, true);
        syncNewDiskInspectHosts();
        syncConfirmButtonState();
      }
    });

    capInput?.addEventListener('input', (e) => {
      const raw = e.target.value;
      f.sizeGb = raw;
      capInput.style.width = `${Math.max(2, String(raw || '0').length + 0.5)}ch`;
      const parsed = Number.parseInt(String(raw || ''), 10);
      syncCapReadout(parsed, false);
      syncNewDiskInspectHosts();
      syncConfirmButtonState();
    });
    syncNewDiskInspectHosts();

    host.querySelector('#stAdvancedToggleRow')?.addEventListener('click', () => {
      f.showAdvancedDiskOptions = !f.showAdvancedDiskOptions;
      rerender();
    });

    bindSteppedEnergySlider(host.querySelector('#stSectorSlider'), {
      count: ST_SECTOR_STOPS.length,
      onStep: (idx) => {
        const stop = ST_SECTOR_STOPS[idx];
        f.sectorFormat = stop.value;
        const valEl = host.querySelector('#stSectorValText');
        const tipEl = host.querySelector('#stSectorTooltip');
        if (valEl) valEl.textContent = stop.label;
        if (tipEl) tipEl.textContent = stop.tip;
      }
    });

    bindSteppedEnergySlider(host.querySelector('#stBlockSlider'), {
      count: ST_BLOCK_STOPS.length,
      onStep: (idx) => {
        const stop = ST_BLOCK_STOPS[idx];
        f.blockSize = stop.value;
        const numEl = host.querySelector('#stBlockNumText');
        const unitEl = host.querySelector('#stBlockUnitText');
        const tipEl = host.querySelector('#stBlockTooltip');
        if (numEl) numEl.textContent = stop.num;
        if (unitEl) {
          unitEl.textContent = stop.unit;
          unitEl.style.display = stop.unit ? '' : 'none';
        }
        if (tipEl) tipEl.textContent = stop.tip;
      }
    });

    host.querySelector('#stIsoSourceInput')?.addEventListener('input', (e) => {
      f.isoSourceDir = e.target.value;
      const tail = formatStorageFileName(e.target.value, '');
      if (tail) {
        f.isoVolumeLabel = tail;
        const volEl = host.querySelector('#stIsoVolumeInput');
        if (volEl) volEl.value = tail;
        if (syncIsoOutputFromVolume(f)) {
          const outEl = host.querySelector('#stIsoOutputInput');
          if (outEl) outEl.value = f.isoOutputPath;
        }
      }
      syncNewIsoInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stIsoVolumeInput')?.addEventListener('input', (e) => {
      f.isoVolumeLabel = e.target.value;
      if (syncIsoOutputFromVolume(f)) {
        const outEl = host.querySelector('#stIsoOutputInput');
        if (outEl) outEl.value = f.isoOutputPath;
      }
      syncNewIsoInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stIsoOutputInput')?.addEventListener('input', (e) => {
      f.isoOutputCustom = true;
      f.isoOutputPath = e.target.value;
      syncNewIsoInspectHost();
      syncConfirmButtonState();
    });
    host.querySelector('#stIsoFolderBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: '选择用于打包 ISO 的宿主机目录',
          mode: 'dir',
          initialPath: f.isoSourceDir || ''
        });
        if (picked) {
          f.isoSourceDir = picked;
          f.isoVolumeLabel = formatStorageFileName(picked, 'NewISO');
          f.isoOutputCustom = false;
          syncIsoOutputFromVolume(f);
          rerender();
        }
        return;
      }
      const folderCandidates = ['C:\\Drivers\\Qualcomm_GPU', 'C:\\Tools\\VirtIO_Drivers'];
      f.isoSourceDir = folderCandidates.find((c) => c !== f.isoSourceDir) || folderCandidates[0];
      f.isoVolumeLabel = formatStorageFileName(f.isoSourceDir, 'NewISO');
      f.isoOutputCustom = false;
      syncIsoOutputFromVolume(f);
      rerender();
    });
    host.querySelector('#stIsoOutputBrowseBtn')?.addEventListener('click', async () => {
      if (ctx.isLive && typeof ctx.openHostFsPicker === 'function') {
        const picked = await ctx.openHostFsPicker({
          title: '选择 ISO 输出文件路径',
          mode: 'saveFile',
          ext: '.iso',
          initialPath: f.isoOutputPath || ctx.defaultVhdPath || '',
          defaultFileName: `${f.isoVolumeLabel || 'NewISO'}.iso`
        });
        if (picked) {
          f.isoOutputCustom = true;
          f.isoOutputPath = picked;
          rerender();
        }
        return;
      }
      f.isoOutputCustom = false;
      syncIsoOutputFromVolume(f);
      rerender();
    });

    host.querySelectorAll('[data-phys-kind]').forEach((btn) => {
      btn.addEventListener('click', () => {
        f.physicalKind = btn.getAttribute('data-phys-kind') || 'disk';
        rerender();
      });
    });
    host.querySelectorAll('[data-phys-disk]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const diskNum = Number(btn.getAttribute('data-phys-disk'));
        const cur = Array.isArray(f.selectedPhysicalDiskNumbers) ? f.selectedPhysicalDiskNumbers : [];
        f.selectedPhysicalDiskNumbers = cur.includes(diskNum) ? cur.filter((x) => x !== diskNum) : [...cur, diskNum];
        rerender();
      });
    });
    host.querySelectorAll('[data-phys-optical]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const optId = btn.getAttribute('data-phys-optical');
        if (!optId) return;
        const cur = Array.isArray(f.selectedPhysicalOpticalIds) ? f.selectedPhysicalOpticalIds : [];
        f.selectedPhysicalOpticalIds = cur.includes(optId) ? cur.filter((x) => x !== optId) : [...cur, optId];
        rerender();
      });
    });

    host.querySelector('#stSlimSlotTrigger')?.addEventListener('click', () => {
      f.showSlimSlotDrawer = !f.showSlimSlotDrawer;
      rerender();
    });
    host.querySelector('#stAutoSlotSwitch')?.addEventListener('click', () => {
      f.autoLocation = !f.autoLocation;
      rerender();
    });
    host.querySelectorAll('[data-st-ctrl-type]').forEach((btn) => {
      btn.addEventListener('click', () => {
        if (btn.disabled) return;
        f.controllerType = btn.getAttribute('data-st-ctrl-type') || 'SCSI';
        rerender();
      });
    });
    host.querySelector('#stCtrlNumberSelect')?.addEventListener('change', (e) => {
      f.controllerNumber = Number(e.target.value);
      rerender();
    });
    host.querySelector('#stCtrlLocationSelect')?.addEventListener('change', (e) => {
      f.location = Number(e.target.value);
      rerender();
    });

    host.querySelector('#stAddBackBtn')?.addEventListener('click', goBackToList);
    document.getElementById('stAddCancelBtn')?.addEventListener('click', goBackToList);

    document.getElementById('stAddConfirmBtn')?.addEventListener('click', async () => {
      if (!activeSlot || isAddStorageConfirmDisabled({ intent, effectiveDriveType, generation, running, f, activeSlot })) return;
      if (ctx.isLive && ctx.serverAdapter) {
        const addBtn = document.getElementById('stAddConfirmBtn');
        if (addBtn) addBtn.disabled = true;
        try {
          if (intent === 'existing') {
            const isDisk = effectiveDriveType === 'HardDisk';
            const chosenPath = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
            await ctx.serverAdapter.addStorageDrive(vm.id, {
              isNew: false,
              isPhysical: false,
              driveType: effectiveDriveType,
              pathOrNumber: chosenPath,
              controllerType: activeSlot.controllerType,
              controllerNumber: activeSlot.controllerNumber,
              location: activeSlot.location
            });
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.(isDisk ? '已挂载虚拟硬盘' : chosenPath ? '已挂载 ISO 光盘映像' : '已添加空光驱');
          } else if (intent === 'new-disk') {
            const savePath = getStorageAddNewDiskPath(f).trim();
            const vhdType = f.vhdType || 'Dynamic';
            const sizeNum = Math.max(1, parseInt(String(f.sizeGb || '128'), 10) || 128);
            await ctx.serverAdapter.addStorageDrive(vm.id, {
              isNew: true,
              isPhysical: false,
              driveType: 'HardDisk',
              pathOrNumber: savePath,
              vhdType,
              sizeGiB: vhdType === 'Differencing' ? null : sizeNum,
              parentPath: vhdType === 'Differencing' ? String(f.parentPath || '').trim() : null,
              sectorFormat: f.sectorFormat || 'Default',
              blockSizeBytes: f.blockSize && Number(f.blockSize) > 0 ? Number(f.blockSize) : null,
              controllerType: activeSlot.controllerType,
              controllerNumber: activeSlot.controllerNumber,
              location: activeSlot.location
            });
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.('已创建并挂载虚拟硬盘');
          } else if (intent === 'new-iso') {
            const outPath = String(f.isoOutputPath || '').trim();
            await ctx.serverAdapter.addStorageDrive(vm.id, {
              isNew: true,
              isPhysical: false,
              driveType: 'DvdDrive',
              isoSourcePath: String(f.isoSourceDir || '').trim(),
              isoOutputPath: outPath,
              isoVolumeLabel: String(f.isoVolumeLabel || 'CDROM').trim() || 'CDROM',
              controllerType: activeSlot.controllerType,
              controllerNumber: activeSlot.controllerNumber,
              location: activeSlot.location
            });
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.('ISO 打包完成并已挂载');
          } else if (intent === 'physical') {
            if (f.physicalKind === 'optical') {
              const { isOpticalAttached, selectedSet } = resolvePhysicalOpticalSelection(HOST_OPTICAL_DRIVES, items, f);
              const pickedOpticals = HOST_OPTICAL_DRIVES.filter((o) => selectedSet.has(o.id) && o.canPassthrough !== false && !isOpticalAttached(o));
              for (let idx = 0; idx < pickedOpticals.length; idx++) {
                const pickedOpt = pickedOpticals[idx];
                const slot = idx === 0 ? activeSlot : planBestStorageSlot(generation, running, 'DvdDrive', ensureStorageState(state, vm, []));
                await ctx.serverAdapter.addStorageDrive(vm.id, {
                  isNew: false,
                  isPhysical: true,
                  driveType: 'DvdDrive',
                  pathOrNumber: pickedOpt.drive || pickedOpt.pnpDeviceId || String(pickedOpt.number),
                  controllerType: slot.controllerType,
                  controllerNumber: slot.controllerNumber,
                  location: slot.location
                });
              }
            } else {
              const { attachedDiskNums, selectedSet } = resolvePhysicalSelection(HOST_PHYSICAL_DISKS, items, f);
              const pickedDisks = HOST_PHYSICAL_DISKS.filter((d) => selectedSet.has(d.number) && d.canPassthrough && !attachedDiskNums.has(d.number));
              for (let idx = 0; idx < pickedDisks.length; idx++) {
                const pickedDisk = pickedDisks[idx];
                const slot = idx === 0 ? activeSlot : planBestStorageSlot(generation, running, 'HardDisk', ensureStorageState(state, vm, []));
                await ctx.serverAdapter.addStorageDrive(vm.id, {
                  isNew: false,
                  isPhysical: true,
                  driveType: 'HardDisk',
                  pathOrNumber: String(pickedDisk.number),
                  physicalDisk: pickedDisk,
                  controllerType: slot.controllerType,
                  controllerNumber: slot.controllerNumber,
                  location: slot.location
                });
              }
            }
            await ctx.refreshVm?.(vm.id);
            state.storageMode = 'list';
            rerender();
            showNotice?.('已添加宿主机物理设备直通');
          }
        } catch (err) {
          if (addBtn) addBtn.disabled = false;
          showNotice?.(err?.message || '添加存储设备失败', 'error');
        }
        return;
      }
      const appendAttachment = (attachment) => {
        items.push({
          ...attachment,
          controllerType: activeSlot.controllerType,
          controllerNumber: activeSlot.controllerNumber,
          controllerLocation: activeSlot.location,
          expanded: false
        });
      };

      if (intent === 'existing') {
        const isDisk = effectiveDriveType === 'HardDisk';
        const chosenPath = String((isDisk ? getStorageAddExistingDiskPath(f) : f.isoPath) || '').trim();
        if (isDisk && !chosenPath) {
          showNotice?.('请填写虚拟磁盘文件路径');
          return;
        }
        appendAttachment({
          id: `st-${Date.now()}`,
          driveType: effectiveDriveType,
          diskType: isDisk || chosenPath ? 'Virtual' : 'Empty',
          vhdType: isDisk ? 'Dynamic' : '',
          vhdFormat: isDisk ? '动态扩展' : '',
          displayName: chosenPath ? formatStorageFileName(chosenPath, isDisk ? '虚拟硬盘.vhdx' : '光驱') : '光驱',
          sizeText: isDisk ? '32.0 GB' : chosenPath ? '4.7 GB' : '',
          capacityText: isDisk ? '128 GB' : '',
          path: chosenPath,
          hasIsoMedia: !isDisk && Boolean(chosenPath),
          isPassthroughStale: false
        });
        state.storageMode = 'list';
        renderDashboardSummary?.();
        rerender();
        showNotice?.(isDisk ? '已挂载虚拟硬盘' : chosenPath ? '已挂载 ISO 光盘映像' : '已添加空光驱');
        return;
      }

      if (intent === 'new-disk') {
        const savePath = getStorageAddNewDiskPath(f).trim() || `D:\\Hyper-V\\Virtual Hard Disks\\disk_${items.length + 1}.vhdx`;
        const vhdType = f.vhdType || 'Dynamic';
        const vhdTypeText = vhdType === 'Fixed' ? '固定大小' : vhdType === 'Differencing' ? '差异' : '动态扩展';
        const sizeNum = Math.max(1, parseInt(String(f.sizeGb || '128'), 10) || 128);
        const capText = vhdType === 'Differencing' ? '128 GB' : `${sizeNum}.0 GB`;
        appendAttachment({
          id: `st-${Date.now()}`,
          driveType: 'HardDisk',
          diskType: 'Virtual',
          vhdType,
          vhdFormat: vhdTypeText,
          parentPath: vhdType === 'Differencing' ? String(f.parentPath || '').trim() : '',
          displayName: formatStorageFileName(savePath, 'new_disk.vhdx'),
          sizeText: vhdType === 'Fixed' ? capText : '4.0 MB',
          capacityText: capText,
          path: savePath,
          hasIsoMedia: false,
          isPassthroughStale: false
        });
        state.storageMode = 'list';
        renderDashboardSummary?.();
        rerender();
        showNotice?.(`已创建并挂载 ${vhdTypeText}`);
        return;
      }

      if (intent === 'new-iso') {
        const outPath = String(f.isoOutputPath || '').trim() || `D:\\Hyper-V\\ISO\\${f.isoVolumeLabel || 'NewISO'}.iso`;
        runProgressFlow({
          steps: ['统计来源目录大小', '生成 ISO / UDF 映像', '挂载光驱到虚拟机'],
          progressStepIndex: 1,
          onComplete: () => {
            appendAttachment({
              id: `st-${Date.now()}`,
              driveType: 'DvdDrive',
              diskType: 'Virtual',
              displayName: formatStorageFileName(outPath, 'NewISO.iso'),
              sizeText: '760.0 MB',
              path: outPath,
              hasIsoMedia: true,
              isPassthroughStale: false
            });
            showNotice?.('ISO 打包完成并已挂载');
          }
        });
        return;
      }

      if (intent === 'physical') {
        const allocateNextSlot = (idx) => {
          if (idx === 0) return activeSlot;
          if (!f.autoLocation) {
            const sameCtrlLocs = getAvailableStorageLocations(f.controllerType, f.controllerNumber, items);
            if (sameCtrlLocs.length > 0) {
              return { controllerType: f.controllerType, controllerNumber: Number(f.controllerNumber), location: sameCtrlLocs[0] };
            }
          }
          return planBestStorageSlot(generation, running, effectiveDriveType, items);
        };

        if (f.physicalKind === 'optical') {
          if (generation !== 1) return;
          const { isOpticalAttached, selectedSet } = resolvePhysicalOpticalSelection(HOST_OPTICAL_DRIVES, items, f);
          const pickedOpticals = HOST_OPTICAL_DRIVES.filter(
            (o) => selectedSet.has(o.id) && o.canPassthrough !== false && !isOpticalAttached(o)
          );
          if (!pickedOpticals.length) return;
          let addedCount = 0;
          pickedOpticals.forEach((pickedOpt, idx) => {
            const nextSlot = allocateNextSlot(idx);
            if (!nextSlot) return;
            items.push({
              id: `st-${Date.now()}-${idx}`,
              driveType: 'DvdDrive',
              diskType: 'Physical',
              displayName: pickedOpt.model,
              pnpDeviceId: pickedOpt.pnpDeviceId,
              sizeText: '',
              path: `\\\\.\\CDROM${pickedOpt.number ?? idx}`,
              hasIsoMedia: false,
              isPassthroughStale: false,
              controllerType: nextSlot.controllerType,
              controllerNumber: nextSlot.controllerNumber,
              controllerLocation: nextSlot.location,
              expanded: false
            });
            addedCount += 1;
          });
          if (!addedCount) {
            showNotice?.('当前没有足够的空闲光驱插槽');
            return;
          }
          f.selectedPhysicalOpticalIds = undefined;
          state.storageMode = 'list';
          renderDashboardSummary?.();
          rerender();
          showNotice?.(addedCount > 1 ? `已添加 ${addedCount} 个宿主物理光驱直通` : '已添加宿主物理光驱直通');
          return;
        }

        const { attachedDiskNums, selectedSet } = resolvePhysicalSelection(HOST_PHYSICAL_DISKS, items, f);
        const pickedDisks = HOST_PHYSICAL_DISKS.filter(
          (d) => selectedSet.has(d.number) && d.canPassthrough && !attachedDiskNums.has(d.number)
        );
        if (!pickedDisks.length) return;
        let addedCount = 0;
        const offlinedNums = [];
        pickedDisks.forEach((pickedDisk, idx) => {
          const nextSlot = allocateNextSlot(idx);
          if (!nextSlot) return;
          const wasOnline = String(pickedDisk.status || '').toLowerCase() === 'online';
          if (wasOnline) {
            pickedDisk.status = 'Offline';
            offlinedNums.push(pickedDisk.number);
          }
          items.push({
            id: `st-${Date.now()}-${idx}`,
            driveType: 'HardDisk',
            diskType: 'Physical',
            displayName: pickedDisk.friendlyName,
            sizeText: pickedDisk.sizeText,
            diskNumber: pickedDisk.number,
            serialNumber: pickedDisk.serialNumber,
            path: `\\\\.\\PhysicalDrive${pickedDisk.number}`,
            hasIsoMedia: false,
            isPassthroughStale: false,
            controllerType: nextSlot.controllerType,
            controllerNumber: nextSlot.controllerNumber,
            controllerLocation: nextSlot.location,
            expanded: false
          });
          addedCount += 1;
        });
        if (!addedCount) {
          showNotice?.('当前没有足够的空闲磁盘插槽');
          return;
        }
        f.selectedPhysicalDiskNumbers = undefined;
        state.storageMode = 'list';
        renderDashboardSummary?.();
        rerender();
        const noticeMsg =
          addedCount > 1
            ? offlinedNums.length > 0
              ? `已添加 ${addedCount} 块物理硬盘（磁盘 ${offlinedNums.join('、')} 已自动脱机）`
              : `已添加 ${addedCount} 块宿主物理硬盘直通`
            : offlinedNums.length === 1
              ? `已将磁盘 ${offlinedNums[0]} 自动脱机并添加直通`
              : '已添加宿主物理存储直通';
        showNotice?.(noticeMsg);
      }
    });
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: 存储列表主视图（完全对齐显卡 .dev-b-card + 展开 .dt-kv-grid + .dev-add-card-row）
  // =========================================================================
  const cardsHtml =
    items.length === 0
      ? renderStorageAddRowCardHtml(true)
      : items
          .map((item, idx) => {
            const meta = resolveStorageTypeMeta(item, items);
            const expanded = item.expanded === true;
            const removeDisabled = item.controllerType === 'IDE' && running;

            const canEjectIsoFirst = meta.isDvd && !meta.isPhysical && item.hasIsoMedia;
            const actionsHtml = `
              <div class="dev-b-actions" data-stop-prop>
                <button class="round-icon-btn" title="设备设置与磁盘工具" data-st-settings="${idx}" type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xF6AA;</span></button>
                ${
                  canEjectIsoFirst
                    ? `<button class="round-icon-btn" title="弹出 ISO（保留光驱，弹出后可断开）" data-st-eject="${idx}" type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xE0BE;</span></button>`
                    : `<button class="round-icon-btn" title="${removeDisabled ? '关闭虚拟机后可移除 IDE 设备' : meta.isDvd && !meta.isPhysical ? '移除光驱设备' : meta.isPhysical ? '断开物理直通（不影响磁盘数据）' : '移除磁盘（保留文件）'}" data-st-remove="${idx}" ${removeDisabled ? 'disabled' : ''} type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xF60A;</span></button>`
                }
                <span class="dev-b-chevron"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></span>
              </div>
            `;

            const detailGridHtml = expanded ? renderStorageDetailGridHtml(meta, renderTitleFirstKvItemHtml) : '';

            const staleBannerHtml = item.isPassthroughStale
              ? `<div style="margin-top:10px;">${renderStorageInlineBannerHtml({
                  severity: 'warning',
                  text: '物理磁盘直通引用已失效：请核对当前设备后重新挂载'
                })}</div>`
              : '';

            return `
              <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
                <div class="dev-b-head" data-st-toggle="${idx}">
                  ${renderStorageIconBadgeHtml(meta, 38)}
                  <div class="dev-b-identity">
                    <div class="dev-b-title">${escapeDeviceHtml(item.displayName)}</div>
                    <div class="dev-b-sub ${meta.hasCaution ? 'is-caution' : ''}">${meta.subParts.map((part) => `<span class="dev-b-sub-part">${escapeDeviceHtml(part)}</span>`).join('')}</div>
                  </div>
                  ${actionsHtml}
                </div>
                ${
                  expanded
                    ? `<div class="dev-b-body">${detailGridHtml}${staleBannerHtml}</div>`
                    : ''
                }
              </div>
            `;
          })
          .join('');

  host.innerHTML = `
    <div class="dev-stack">
      <div style="display:flex;flex-direction:column;gap:10px;">
        ${items.length > 0 ? renderStorageAddRowCardHtml(false) : ''}
        ${cardsHtml}
      </div>
    </div>
  `;

  host.querySelectorAll('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });
  host.querySelectorAll('[data-st-toggle]').forEach((hdr) => {
    hdr.addEventListener('click', () => {
      const idx = Number(hdr.getAttribute('data-st-toggle'));
      if (items[idx]) {
        items[idx].expanded = !(items[idx].expanded === true);
        rerender();
      }
    });
  });
  host.querySelectorAll('[data-st-settings]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-st-settings'));
      const target = items[idx];
      if (!target) return;
      state.storageSettingsTargetId = target.id;
      state.storageSettingsDraft = null;
      ensureStorageSettingsDraft(state, vm, target);
      state.storageMode = 'settings';
      rerender();
    });
  });
  host.querySelectorAll('[data-st-eject]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const idx = Number(btn.getAttribute('data-st-eject'));
      const target = items[idx];
      if (!target) return;
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevRef = vm.storageItems;
          await ctx.serverAdapter.modifyDvdMedia(vm.id, target, '');
          if (vm.storageItems === prevRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice('已弹出介质，光驱保留');
        } catch (err) {
          btn.disabled = false;
          showNotice(err?.message || '弹出介质失败', 'error');
        }
        return;
      }
      target.path = '';
      target.diskType = 'Empty';
      target.hasIsoMedia = false;
      target.displayName = '光驱';
      target.sizeText = '';
      renderDashboardSummary?.();
      rerender();
      showNotice('已弹出介质，光驱保留');
    });
  });
  host.querySelectorAll('[data-st-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      if (btn.disabled) return;
      const idx = Number(btn.getAttribute('data-st-remove'));
      const target = items[idx];
      if (ctx.isLive && ctx.serverAdapter && target) {
        try {
          btn.disabled = true;
          const prevRef = vm.storageItems;
          await ctx.serverAdapter.removeStorageDrive(vm.id, target);
          if (vm.storageItems === prevRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice('已移除磁盘（文件已保留）');
        } catch (err) {
          btn.disabled = false;
          showNotice(err?.message || '移除存储设备失败', 'error');
        }
        return;
      }
      items.splice(idx, 1);
      renderDashboardSummary?.();
      rerender();
      showNotice('已移除磁盘（文件已保留）');
    });
  });
  host.querySelector('#stOpenAddBtn')?.addEventListener('click', () => {
    state.storageMode = 'add';
    rerender();
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}

/* ============================================================================
 * Network Adapter Workbench (Unified Guided-Add + Read-Only List + 1-Screen Chip Policy)
 * ============================================================================ */

const AVAILABLE_VSWITCHES = [
  {
    id: 'sw-default',
    name: 'Default Switch',
    mode: 'NAT',
    subnet: '172.24.112.0/20',
    desc: '自动共享宿主机外网连接，开箱即用（95% 场景推荐）'
  },
  {
    id: 'sw-ext',
    name: 'External vSwitch',
    mode: '外部桥接',
    subnet: 'Intel I226-V 2.5GbE',
    desc: '直接桥接物理网卡，与局域网设备处于同一物理网段'
  },
  {
    id: 'sw-iso',
    name: 'Lab Isolated',
    mode: '内部隔离',
    subnet: '10.10.0.0/24',
    desc: '仅宿主机与同交换机虚拟机内部互通，与外网物理隔离'
  }
];

function formatNicMac(raw = '') {
  return formatNicMacColon(raw);
}

function buildDefaultNicTemplates(scenario = 'single') {
  if (scenario === 'empty') return [];
  const primary = {
    id: 'nic-1',
    name: '网络适配器',
    isConnected: true,
    switchName: 'Default Switch',
    macAddress: '00:15:5D:01:2A:0B',
    isStaticMac: false,
    ipv4: ['172.24.118.94'],
    ipv6: ['fe80::215:5dff:fe01:2a0b'],
    vlanMode: 'Off', // 'Off' | 'Access' | 'Trunk' | 'Private'
    accessVlanId: 20,
    nativeVlanId: 1,
    trunkAllowedVlans: '10, 20, 30-40',
    pvlanMode: 'Isolated', // 'Isolated' | 'Community' | 'Promiscuous'
    pvlanPrimaryId: 100,
    pvlanSecondaryId: 101,
    bandwidthLimitMbps: 0,
    stormLimit: 0,
    macSpoofing: false,
    dhcpGuard: false,
    routerGuard: false,
    teamingAllowed: false,
    monitorMode: 'None', // 'None' | 'Source' | 'Destination'
    vmqEnabled: true,
    sriovEnabled: false,
    ipsecOffloadEnabled: true,
    expanded: true,
    activeSubTab: 'connection', // 'connection' | 'vlan' | 'bandwidth' | 'security'
    advDrawerOpen: false
  };
  if (scenario !== 'multi') return [primary];
  return [
    { ...primary, expanded: true },
    {
      ...primary,
      id: 'nic-2',
      name: '网络适配器 2',
      isConnected: true,
      switchName: 'External vSwitch',
      macAddress: '00:15:5D:01:2A:0C',
      isStaticMac: true,
      ipv4: ['192.168.1.128'],
      ipv6: ['240e:3b0:1280:1::128', 'fe80::215:5dff:fe01:2a0c'],
      vlanMode: 'Access',
      accessVlanId: 20,
      bandwidthLimitMbps: 1000,
      sriovEnabled: true,
      macSpoofing: true,
      expanded: false
    },
    {
      ...primary,
      id: 'nic-3',
      name: '网络适配器 3',
      isConnected: false,
      switchName: 'Lab Isolated',
      macAddress: '00:15:5D:01:2A:0D',
      isStaticMac: false,
      ipv4: [],
      ipv6: [],
      vlanMode: 'Off',
      expanded: false
    }
  ];
}

export function resetNetworkAdaptersForScenario(state, vm, scenario = 'single') {
  if (!state.networkAdaptersByVm) state.networkAdaptersByVm = {};
  const list = buildDefaultNicTemplates(scenario);
  state.networkAdaptersByVm[vm.id] = list;
  state.nicEditTargetId = list[0]?.id || null;
  state.nicPolicyDraft = null;
  state.nicPolicyDraftVmId = null;
  if (scenario === 'empty' && state.nicMode === 'policy') {
    state.nicMode = 'list';
  }
  syncVmAdaptersFromNetworkState(state, vm);
}

export function syncVmAdaptersFromNetworkState(state, vm) {
  const list = state.networkAdaptersByVm?.[vm.id] || [];
  const prevList = Array.isArray(vm.adapters) ? vm.adapters : [];
  vm.adapters = networkItemsToVmAdapters(list, prevList);
}

let activeSwitchesCatalog = AVAILABLE_VSWITCHES;

function getActiveHostSwitches(state) {
  if (activeSwitchesCatalog !== AVAILABLE_VSWITCHES) {
    return activeSwitchesCatalog;
  }
  const mode = state.nicHostSwitches || 'one';
  if (mode === 'none') return [];
  if (mode === 'one') return [AVAILABLE_VSWITCHES[0]];
  return AVAILABLE_VSWITCHES;
}

function getVmGeneration(_state, vm) {
  return Number(vm?.generation) === 1 ? 1 : 2;
}

export function ensureNetworkState(state, vm) {
  if (!state.networkAdaptersByVm) state.networkAdaptersByVm = {};
  if (!Array.isArray(state.networkAdaptersByVm[vm.id])) {
    if (Array.isArray(vm?.adapters) && vm.adapters.length > 0) {
      state.networkAdaptersByVm[vm.id] = vm.adapters.map((a, idx) => createNicAdapterState(a, idx));
    } else {
      state.networkAdaptersByVm[vm.id] = buildDefaultNicTemplates(state.nicScenario || 'single');
    }
  }
  if (!state.nicVariant) state.nicVariant = 'unified';
  if (!state.nicScenario) state.nicScenario = 'single';
  if (!state.nicMode) state.nicMode = 'list';
  state.nicPolicyTab = normalizeNicPolicyTab(state.nicPolicyTab);
  if (!state.nicHostSwitches) state.nicHostSwitches = 'one';
  if (!state.nicAddForm) {
    state.nicAddForm = {
      isLegacy: false,
      targetSwitch: 'Default Switch', // or '__disconnected__'
      isStaticMac: false,
      staticMac: ''
    };
  }
  const activeSwitches = getActiveHostSwitches(state);
  if (activeSwitches.length === 0) {
    state.nicAddForm.targetSwitch = '__disconnected__';
  } else if (
    state.nicAddForm.targetSwitch !== '__disconnected__' &&
    !activeSwitches.some((s) => s.name === state.nicAddForm.targetSwitch)
  ) {
    state.nicAddForm.targetSwitch = activeSwitches[0].name;
  }
  if (getVmGeneration(state, vm) === 2 || vm?.running) {
    state.nicAddForm.isLegacy = false;
  }
  return state.networkAdaptersByVm[vm.id];
}

function getNicFeatureBadges(nic) {
  const badges = [];
  if (nic.isLegacy) {
    badges.push('旧版');
  }
  if (nic.vlanMode === 'Access' && Number(nic.accessVlanId) > 0) {
    badges.push(`VLAN ${nic.accessVlanId}`);
  } else if (nic.vlanMode === 'Trunk') {
    badges.push(`Trunk (${nic.nativeVlanId || 1})`);
  } else if (nic.vlanMode === 'Private') {
    badges.push(`PVLAN ${nic.pvlanPrimaryId || 100}`);
  }
  if (Number(nic.bandwidthLimitMbps) > 0) {
    const lim = Number(nic.bandwidthLimitMbps);
    badges.push(lim >= 1000 && lim % 1000 === 0 ? `限速 ${lim / 1000} Gbps` : `限速 ${lim} Mbps`);
  }
  if (nic.sriovEnabled) {
    badges.push('SR-IOV');
  }
  if (nic.macSpoofing) {
    badges.push('允许 MAC 欺骗');
  }
  if (nic.monitorMode && nic.monitorMode !== 'None') {
    badges.push(nic.monitorMode === 'Source' ? '镜像: 源' : '镜像: 目标');
  }
  return badges;
}

function renderNicAddRowCardHtml(isEmpty = false) {
  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="nicAddAdapterBtn" type="button">
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
        <div>
          <div class="dev-add-card-title">添加网卡</div>
        </div>
      </div>
    </button>
  `;
}

function nicAddresses(value) {
  return Array.isArray(value) ? value : typeof value === 'string' && value ? [value] : [];
}

function renderNicIpKvGridHtml(nic, running, renderTitleFirstKvItemHtml) {
  const ipv4List = running && nic.isConnected ? nicAddresses(nic.ipv4) : [];
  const ipv6List = running && nic.isConnected ? nicAddresses(nic.ipv6) : [];
  const ipv4Text = ipv4List.length > 0 ? ipv4List.join('，') : '--';
  const ipv6Text = ipv6List.length > 0 ? ipv6List.join('，') : '--';

  return `
    <div class="dt-kv-grid is-title-first is-2col" style="margin-top:2px;">
      ${renderTitleFirstKvItemHtml({
        title: 'IPv4 地址',
        stateText: escapeDeviceHtml(ipv4Text),
        copyVal: ipv4List[0] ? escapeDeviceHtml(ipv4List[0]) : ''
      })}
      ${renderTitleFirstKvItemHtml({
        title: 'IPv6 地址',
        stateText: escapeDeviceHtml(ipv6Text),
        copyVal: ipv6List[0] ? escapeDeviceHtml(ipv6List[0]) : ''
      })}
    </div>
  `;
}

function renderNicReadOnlyKvBodyHtml(nic, running, renderTitleFirstKvItemHtml) {
  const typeText = nic.isLegacy ? '旧版网卡' : '标准网卡';
  const macFormatted = formatNicMac(nic.macAddress);

  const ipv4List = running && nic.isConnected ? nicAddresses(nic.ipv4) : [];
  const ipv6List = running && nic.isConnected ? nicAddresses(nic.ipv6) : [];
  const ipv4Text = ipv4List.length > 0 ? ipv4List.join('，') : '--';
  const ipv6Text = ipv6List.length > 0 ? ipv6List.join('，') : '--';

  const policyParts = [];
  if (nic.vlanMode === 'Access') policyParts.push(`VLAN ${nic.accessVlanId || 20}`);
  else if (nic.vlanMode === 'Trunk') policyParts.push(`Trunk (${nic.nativeVlanId || 1})`);
  else if (nic.vlanMode === 'Private') policyParts.push(`PVLAN ${nic.pvlanPrimaryId || 100}`);

  if (Number(nic.bandwidthLimitMbps) > 0) {
    const lim = Number(nic.bandwidthLimitMbps);
    policyParts.push(lim >= 1000 && lim % 1000 === 0 ? `限速 ${lim / 1000}G` : `限速 ${lim}M`);
  }
  if (nic.sriovEnabled) policyParts.push('SR-IOV');
  if (nic.macSpoofing) policyParts.push('允许 MAC 欺骗');
  if (nic.dhcpGuard) policyParts.push('DHCP 防护');
  if (nic.routerGuard) policyParts.push('路由器防护');
  if (nic.teamingAllowed) policyParts.push('网卡组队');
  if (nic.monitorMode === 'Source') policyParts.push('镜像源');
  else if (nic.monitorMode === 'Destination') policyParts.push('镜像目标');

  const policyTileHtml =
    policyParts.length > 0
      ? renderTitleFirstKvItemHtml({
          title: '端口策略',
          stateText: escapeDeviceHtml(policyParts.join('，')),
          wide: true
        })
      : '';

  return `
    <div class="dt-kv-grid is-title-first is-2col">
      ${renderTitleFirstKvItemHtml({
        title: '网卡类型',
        stateText: escapeDeviceHtml(typeText)
      })}
      ${renderTitleFirstKvItemHtml({
        title: 'MAC 地址',
        stateText: escapeDeviceHtml(macFormatted || '尚未分配'),
        copyVal: macFormatted ? escapeDeviceHtml(macFormatted) : ''
      })}
      ${renderTitleFirstKvItemHtml({
        title: 'IPv4 地址',
        stateText: escapeDeviceHtml(ipv4Text),
        copyVal: ipv4List[0] ? escapeDeviceHtml(ipv4List[0]) : ''
      })}
      ${renderTitleFirstKvItemHtml({
        title: 'IPv6 地址',
        stateText: escapeDeviceHtml(ipv6Text),
        copyVal: ipv6List[0] ? escapeDeviceHtml(ipv6List[0]) : ''
      })}
    </div>
  `;
}

/* ============================================================================
 * Flat-Expanded Port Policy Editor (Aligned with WinUI SettingsFieldPanel)
 * ============================================================================ */
function renderNicSwitchCardHtml({ title, desc, disabledReason = '', reasonTone = 'action', idx, key, checked, disabled = false, extraCls = '', renderSettingLabelHtml }) {
  const isOn = !disabled && Boolean(checked);
  return `
    <div class="isa-card uniform-1row ${extraCls} ${disabled ? 'is-disabled' : ''}">
      <div class="isa-card-row">
        ${renderSettingLabelHtml(title, desc, disabledReason, reasonTone)}
        <div
          class="winui-switch ${isOn ? 'on' : ''} ${disabled ? 'disabled is-locked' : ''}"
          data-custom-switch="true"
          data-nic-toggle="${idx}:${key}"
          role="switch"
          aria-checked="${isOn}"
          aria-disabled="${disabled}"
        >
          <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
        </div>
      </div>
    </div>
  `;
}

function renderNicVlanSliderCardHtml({ title, desc, idx, field, value, defaultVal = 1, span2 = false, renderSettingLabelHtml }) {
  const min = 1;
  const max = 4094;
  const numVal = Math.max(min, Math.min(max, parseInt(value ?? defaultVal, 10) || defaultVal));
  const ratio = ((numVal - min) / (max - min)).toFixed(4);
  const inputWidth = `${Math.max(1.8, String(numVal).length + 0.5)}ch`;

  return `
    <div class="energy-card compact-head-mode ${span2 ? 'span-2' : ''}" data-nic-slider-card="${idx}:${field}">
      <div class="energy-card-head">
        ${renderSettingLabelHtml(title, desc)}
        <div class="energy-val-group">
          <div class="energy-val-inline">
            <input
              type="text"
              class="energy-num-input compact-num"
              data-nic-slider-input="${idx}:${field}"
              value="${numVal}"
              style="width:${inputWidth};"
            />
          </div>
        </div>
      </div>
      <div
        class="winui-energy-slider mode-fader thumb-slim-bar"
        data-nic-slider="${idx}:${field}"
        data-min="${min}"
        data-max="${max}"
        style="--energy-ratio:${ratio};"
        role="slider"
        aria-valuemin="${min}"
        aria-valuemax="${max}"
        aria-valuenow="${numVal}"
        tabindex="0"
      >
        <div class="winui-energy-tooltip" data-nic-slider-tooltip="${idx}:${field}">VLAN ${numVal}</div>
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
    </div>
  `;
}

function renderNicVlanGridHtml(nic, idx, renderSettingLabelHtml) {
  const vlanMode = nic.vlanMode || 'Off';
  let vlanSubHtml = '';

  if (vlanMode === 'Access') {
    vlanSubHtml = renderNicVlanSliderCardHtml({
      title: '接入 VLAN ID',
      desc: '该端口仅收发此单一 VLAN 标签流量，有效范围 1 至 4094',
      idx,
      field: 'accessVlanId',
      value: nic.accessVlanId,
      defaultVal: 20,
      span2: true,
      renderSettingLabelHtml
    });
  } else if (vlanMode === 'Trunk') {
    vlanSubHtml = `
      ${renderNicVlanSliderCardHtml({
        title: '本征 VLAN',
        desc: '未标记帧所属的默认 VLAN，有效范围 1 至 4094',
        idx,
        field: 'nativeVlanId',
        value: nic.nativeVlanId,
        defaultVal: 1,
        span2: true,
        renderSettingLabelHtml
      })}
      <div class="isa-card uniform-1row span-2">
        <div class="isa-card-row">
          ${renderSettingLabelHtml('允许的 VLAN 列表', '支持逗号与区间，例如 10, 20, 30-40')}
          <input type="text" class="winui-textbox" data-nic-field="${idx}:trunkAllowedVlans" style="width:240px;" value="${escapeDeviceHtml(nic.trunkAllowedVlans ?? '')}" placeholder="10, 20-30" />
        </div>
      </div>
    `;
  } else if (vlanMode === 'Private') {
    const pvRole = nic.pvlanMode || 'Isolated';
    const hideSecondary = pvRole === 'Promiscuous';
    vlanSubHtml = `
      <div class="isa-card uniform-1row span-2">
        <div class="isa-card-row">
          ${renderSettingLabelHtml('专用 VLAN 端口角色', '隔离端口仅可与混杂端口通信，团体端口可在同团体内互访')}
          <div class="isa-pill-track cols-3" style="width:240px;flex-shrink:0;">
            <button type="button" class="isa-pill-btn ${pvRole === 'Isolated' ? 'active' : ''}" data-nic-pvlan-role="${idx}:Isolated">隔离</button>
            <button type="button" class="isa-pill-btn ${pvRole === 'Community' ? 'active' : ''}" data-nic-pvlan-role="${idx}:Community">团体</button>
            <button type="button" class="isa-pill-btn ${pvRole === 'Promiscuous' ? 'active' : ''}" data-nic-pvlan-role="${idx}:Promiscuous">混杂</button>
          </div>
        </div>
      </div>
      ${renderNicVlanSliderCardHtml({
        title: '主 VLAN ID',
        desc: '指定主 VLAN 编号，有效范围 1 至 4094',
        idx,
        field: 'pvlanPrimaryId',
        value: nic.pvlanPrimaryId,
        defaultVal: 100,
        span2: hideSecondary,
        renderSettingLabelHtml
      })}
      ${
        hideSecondary
          ? ''
          : renderNicVlanSliderCardHtml({
              title: '辅助 VLAN ID',
              desc: '指定次级隔离或团体 VLAN 编号，有效范围 1 至 4094',
              idx,
              field: 'pvlanSecondaryId',
              value: nic.pvlanSecondaryId,
              defaultVal: 101,
              span2: false,
              renderSettingLabelHtml
            })
      }
    `;
  }

  return `
    <div class="isa-grid-2x2">
      <div class="isa-card uniform-1row span-2">
        <div class="isa-card-row">
          ${renderSettingLabelHtml('VLAN 模式', '划分虚拟局域网隔离广播域，支持 Access、Trunk 与 PVLAN 模式')}
          <div class="isa-pill-track cols-4" style="width:320px;flex-shrink:0;">
            <button type="button" class="isa-pill-btn ${vlanMode === 'Off' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Off">关闭</button>
            <button type="button" class="isa-pill-btn ${vlanMode === 'Access' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Access">Access</button>
            <button type="button" class="isa-pill-btn ${vlanMode === 'Trunk' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Trunk">Trunk</button>
            <button type="button" class="isa-pill-btn ${vlanMode === 'Private' ? 'active' : ''}" data-nic-vlan-mode="${idx}:Private">PVLAN</button>
          </div>
        </div>
      </div>
      ${vlanSubHtml}
    </div>
  `;
}

const NIC_STEPPED_SLIDER_SPECS = {
  bandwidthLimitMbps: {
    stops: [0, 1, 5, 10, 20, 50, 100, 200, 300, 500, 1000, 2500, 5000, 10000],
    unit: 'Mbps',
    zeroLabel: '不限速',
    title: '出站带宽上限',
    desc: '限制此网卡向外部发送数据的最大速率，0 表示不限速'
  },
  stormLimit: {
    stops: [0, 50, 100, 200, 500, 1000, 2000, 5000, 10000],
    unit: '包/秒',
    zeroLabel: '不限制',
    title: '风暴限制',
    desc: '限制每秒广播、组播与未知单播风暴流量上限，0 表示不限制'
  }
};

function formatNicSteppedSliderDisplay(field, rawVal) {
  const spec = NIC_STEPPED_SLIDER_SPECS[field] || NIC_STEPPED_SLIDER_SPECS.bandwidthLimitMbps;
  const val = Math.max(0, parseInt(rawVal ?? 0, 10) || 0);
  const tooltipText = val === 0 ? spec.zeroLabel : `${val} ${spec.unit}`;
  return { val, tooltipText, spec };
}

function renderNicSteppedSliderCardHtml(nic, idx, field, renderSettingLabelHtml) {
  const { val, tooltipText, spec } = formatNicSteppedSliderDisplay(field, nic[field]);
  const stopPos = getSteppedStopPos(spec.stops, val);
  const ratio = stopPos / Math.max(1, spec.stops.length - 1);
  const inputWidth = `${Math.max(1.8, String(val).length + 0.5)}ch`;

  return `
    <div class="energy-card compact-head-mode span-2" data-nic-stepped-card="${idx}:${field}">
      <div class="energy-card-head">
        ${renderSettingLabelHtml(spec.title, spec.desc)}
        <div class="energy-val-group">
          <div class="energy-val-inline">
            <input
              type="text"
              class="energy-num-input compact-num"
              data-nic-stepped-input="${idx}:${field}"
              value="${val}"
              style="width:${inputWidth};"
            />
            <span class="energy-num-unit">${spec.unit}</span>
          </div>
        </div>
      </div>
      ${renderEnergySliderTrackHtml({
        id: `nicSteppedSlider-${field}-${idx}`,
        max: spec.stops.length - 1,
        value: Math.round(stopPos),
        ratio,
        tooltipText,
        tooltipId: `nicSteppedTooltip-${field}-${idx}`
      })}
    </div>
  `;
}

function renderNicBandwidthCardHtml(nic, idx, renderSettingLabelHtml) {
  return renderNicSteppedSliderCardHtml(nic, idx, 'bandwidthLimitMbps', renderSettingLabelHtml);
}

function renderNicBandwidthGridHtml(nic, idx, renderSettingLabelHtml) {
  return `<div class="isa-grid-2x2">${renderNicBandwidthCardHtml(nic, idx, renderSettingLabelHtml)}</div>`;
}

function resolveNicSriovState(nic) {
  const swObj = nic.isConnected
    ? activeSwitchesCatalog.find((s) => (nic.switchId ? s.id === nic.switchId : s.name === nic.switchName))
    : null;
  let disabled = false;
  let reason = '';
  let tone = 'action';
  if (nic.isLegacy) {
    disabled = true;
    reason = '旧版模拟网卡不支持 SR-IOV 硬件直通';
    tone = 'hard';
  } else if (!nic.isConnected) {
    disabled = true;
    reason = '需要先连接支持 SR-IOV 的外部虚拟交换机';
  } else if (swObj && swObj.iovEnabled === false) {
    disabled = true;
    reason = '当前虚拟交换机未启用 SR-IOV';
  } else if (swObj && Number.isFinite(Number(swObj.iovVfRemaining)) && Number(swObj.iovVfRemaining) <= 0 && !nic.sriovEnabled) {
    disabled = true;
    reason = '当前虚拟交换机已无可用 SR-IOV 虚拟功能（VF）';
  }
  return { disabled, reason, tone };
}

function buildNicSriovBypassBannerHtml(nic) {
  if (!nic?.sriovEnabled) return '';
  return buildNicInfobarHtml({
    severity: 'warning',
    title: '已开启 SR-IOV 硬件直通，数据流量将绕过虚拟交换机，端口限速、端口镜像及部分软交换策略可能不生效'
  });
}

function renderNicSecurityGridHtml(nic, idx, renderSettingLabelHtml) {
  const mon = nic.monitorMode || 'None';
  const sriov = resolveNicSriovState(nic);
  const toggles = [
    { key: 'macSpoofing', title: '允许 MAC 欺骗', desc: '允许虚拟机修改发出帧的源 MAC 地址，软路由、嵌套虚拟化或负载均衡场景需开启' },
    { key: 'teamingAllowed', title: '允许网卡组队', desc: '仅开启组队权限，需进入虚拟机系统内将此网卡与同一台虚拟机的其他网卡绑定聚合，不可在此选择成员' },
    { key: 'dhcpGuard', title: 'DHCP 防护', desc: '拦截来自该虚拟机的非法 DHCP 响应报文，防止局域网地址欺骗' },
    { key: 'routerGuard', title: '路由器防护', desc: '拦截来自该虚拟机的非法 IPv6 路由器通告与重定向报文' }
  ];

  return `
    <div class="isa-grid-2x2">
      ${toggles
        .map((t) =>
          renderNicSwitchCardHtml({
            title: t.title,
            desc: t.desc,
            idx,
            key: t.key,
            checked: nic[t.key],
            renderSettingLabelHtml
          })
        )
        .join('')}
      <div class="isa-card uniform-1row span-2">
        <div class="isa-card-row">
          ${renderSettingLabelHtml('端口镜像', '将此网卡设为端口流量抓包监控的源端口或接收镜像的目标端口')}
          <div class="isa-pill-track cols-3" style="width:240px;flex-shrink:0;">
            <button type="button" class="isa-pill-btn ${mon === 'None' ? 'active' : ''}" data-nic-mirror-mode="${idx}:None">禁用</button>
            <button type="button" class="isa-pill-btn ${mon === 'Source' ? 'active' : ''}" data-nic-mirror-mode="${idx}:Source">源端口</button>
            <button type="button" class="isa-pill-btn ${mon === 'Destination' ? 'active' : ''}" data-nic-mirror-mode="${idx}:Destination">目标端口</button>
          </div>
        </div>
      </div>
      ${renderNicSteppedSliderCardHtml(nic, idx, 'stormLimit', renderSettingLabelHtml)}
      ${renderNicSwitchCardHtml({
        title: 'SR-IOV 硬件直通',
        desc: '为虚拟机直通物理网卡硬件通道，启用后将绕过软交换机策略、镜像与限速',
        disabledReason: sriov.reason,
        reasonTone: sriov.tone,
        idx,
        key: 'sriovEnabled',
        checked: nic.sriovEnabled,
        disabled: sriov.disabled,
        extraCls: 'span-2',
        renderSettingLabelHtml
      })}
    </div>
    ${buildNicSriovBypassBannerHtml(nic)}
  `;
}

function validateTrunkVlanList(raw) {
  const text = String(raw || '').trim();
  if (!text) return 'Trunk 模式下须填写允许的 VLAN，示例 10, 20, 30-40';
  const parts = text.split(',').map((s) => s.trim()).filter(Boolean);
  if (parts.length === 0) return 'Trunk 允许的 VLAN 列表不能为空';
  for (const part of parts) {
    const bounds = part.split('-').map((s) => s.trim());
    if (bounds.length > 2) return `VLAN 格式无效：${part}，示例 10, 30-40`;
    const first = Number(bounds[0]);
    if (!Number.isInteger(first) || first < 1 || first > 4094) {
      return `VLAN 编号“${bounds[0]}”须在 1 至 4094 之间`;
    }
    if (bounds.length === 2) {
      const last = Number(bounds[1]);
      if (!Number.isInteger(last) || last < first || last > 4094) {
        return `VLAN 范围“${part}”无效，须在 1 至 4094 内且终止不小于起始`;
      }
    }
  }
  return null;
}

function buildDeviceInlineBannerHtml({ severity = 'info', title, desc = '', actionHtml = '' }) {
  const sevCls = severity === 'error' ? '' : `is-${severity}`;
  const badgeGlyph = ST_PARENT_BADGE_GLYPHS[severity] || ST_PARENT_BADGE_GLYPHS.info;
  return `
    <div class="winui-floating-banner is-inline ${sevCls}" role="status">
      <span class="winui-floating-banner-badge">${badgeGlyph}</span>
      <div class="nic-banner-line">
        <span class="nic-banner-title">${escapeDeviceHtml(title)}</span>
        ${desc ? `<span class="nic-banner-detail">${escapeDeviceHtml(desc)}</span>` : ''}
      </div>
      ${actionHtml}
    </div>
  `;
}

function buildNicInfobarHtml({ severity = 'info', title, desc = '' }) {
  return buildDeviceInlineBannerHtml({ severity, title, desc });
}

function buildNicVlanContextInfobarHtml(nic) {
  const mode = nic.vlanMode || 'Off';
  if (mode === 'Off') return '';

  if (mode === 'Trunk') {
    const syntaxErr = validateTrunkVlanList(nic.trunkAllowedVlans);
    if (syntaxErr) {
      return buildNicInfobarHtml({
        severity: 'error',
        title: syntaxErr
      });
    }
  }

  const pvRole = nic.pvlanMode || 'Isolated';
  if (!nic.isConnected) {
    return buildNicInfobarHtml({
      severity: 'info',
      title: '未连接虚拟交换机，策略将在接入后生效'
    });
  }

  const swObj = activeSwitchesCatalog.find((s) => nic.switchId ? s.id === nic.switchId : s.name === nic.switchName);
  const swMode = swObj?.mode || 'NAT';

  if (swMode === 'NAT') {
    return buildNicInfobarHtml({
      severity: 'warning',
      title: 'NAT 交换机开启 VLAN 后无法访问外网'
    });
  }

  if (swMode === '外部桥接') {
    return buildNicInfobarHtml({
      severity: 'info',
      title: '需物理网卡与上游交换机放行对应 VLAN'
    });
  }

  if (mode === 'Trunk') {
    return buildNicInfobarHtml({
      severity: 'info',
      title: '须在虚拟机系统内配置对应 VLAN 子接口'
    });
  }

  if (mode === 'Private' && pvRole !== 'Promiscuous') {
    return buildNicInfobarHtml({
      severity: 'info',
      title: '隔离与团体端口需同主 VLAN 混杂端口才可通网关'
    });
  }

  return '';
}

function normalizeNicPolicyTab(tab) {
  if (tab === 'vlan') return 'vlan';
  if (tab === 'security' || tab === 'offload' || tab === 'more' || tab === 'advanced') return 'security';
  return 'connection';
}

function toNicTabIconEntity(raw, fallbackHex) {
  const hex = String(raw || '').replace(/[^0-9A-Fa-f]/g, '').toUpperCase();
  return `&#x${/^[0-9A-F]{4,5}$/.test(hex) ? hex : fallbackHex};`;
}

function renderNicOneScreenConvergedEditorHtml(
  nic,
  idx,
  running,
  renderSettingLabelHtml,
  activePolicyTab = 'connection',
  trailingActionsHtml = '',
  policyIconOverrides = null,
  pivotOpts = {}
) {
  const macLocked = running;
  const tab = normalizeNicPolicyTab(activePolicyTab);
  const switchOptionsHtml = [
    `<option value="__disconnected__" ${!nic.isConnected ? 'selected' : ''}>未连接</option>`,
    ...activeSwitchesCatalog.map(
      (sw) =>
        `<option value="${escapeDeviceHtml(sw.name)}" ${nic.isConnected && nic.switchName === sw.name ? 'selected' : ''}>${escapeDeviceHtml(sw.name)}</option>`
    )
  ].join('');

  const advIcon = toNicTabIconEntity(policyIconOverrides?.security, 'E71C');
  const advLabel = String(policyIconOverrides?.securityLabel || '').trim() || '策略';

  const policyTabs = [
    { key: 'connection', icon: '&#xE71B;', label: '连接' },
    { key: 'vlan', icon: '&#xE8EC;', label: 'VLAN' },
    { key: 'security', icon: advIcon, label: advLabel }
  ];

  const tabsHtml = renderPivotTrackHtml(
    policyTabs
      .map(
        (t) => `
          <button class="st-pivot-btn ${tab === t.key ? 'active' : ''}" data-nic-policy-tab="${t.key}" type="button" role="tab" aria-selected="${tab === t.key}">
            <span class="fi" style="font-size:15px;">${t.icon}</span>
            <span>${t.label}</span>
          </button>
        `
      )
      .join(''),
    trailingActionsHtml,
    pivotOpts
  );

  let bodyHtml = '';
  if (tab === 'connection') {
    bodyHtml = `
      <div class="nic-policy-group">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('虚拟交换机', '切换网卡接入的虚拟交换机，或设为“未连接”拔出虚拟网线')}
              <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
                <select class="winui-select" data-nic-switch-select="${idx}" style="width:240px;">
                  ${switchOptionsHtml}
                </select>
              </div>
            </div>
          </div>

          <div class="isa-card uniform-1row span-2 ${macLocked ? 'is-disabled' : ''}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml('静态 MAC 地址', '关闭时由地址池自动分配，开启后可手动指定 12 位十六进制静态 MAC 地址', macLocked ? '关闭虚拟机后可设置静态 MAC 地址' : '')}
              <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
                ${
                  nic.isStaticMac
                    ? `<input type="text" class="winui-textbox" data-nic-mac-input="${idx}" style="width:156px;height:30px;font-family:Consolas,monospace;font-size:12.5px;" value="${escapeDeviceHtml(formatNicMac(nic.macAddress))}" placeholder="00:15:5D:01:2A:0E" ${macLocked ? 'disabled' : ''} />`
                    : `<span class="nic-mac-preview">${escapeDeviceHtml(formatNicMac(nic.macAddress) || '尚未分配')}</span>`
                }
                <div
                  class="winui-switch ${nic.isStaticMac ? 'on' : ''} ${macLocked ? 'disabled is-locked' : ''}"
                  data-nic-static-mac-toggle="${idx}"
                  data-custom-switch="true"
                  role="switch"
                  aria-checked="${Boolean(nic.isStaticMac)}"
                  aria-disabled="${macLocked}"
                >
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                </div>
              </div>
            </div>
          </div>

          ${renderNicBandwidthCardHtml(nic, idx, renderSettingLabelHtml)}
        </div>
        ${buildNicSriovBypassBannerHtml(nic)}
      </div>
    `;
  } else if (tab === 'vlan') {
    const vlanWarnHtml = buildNicVlanContextInfobarHtml(nic);
    bodyHtml = `
      <div class="nic-policy-group">
        ${renderNicVlanGridHtml(nic, idx, renderSettingLabelHtml)}
        <div data-nic-vlan-warn="${idx}" ${vlanWarnHtml ? '' : 'hidden'}>${vlanWarnHtml}</div>
      </div>
    `;
  } else {
    bodyHtml = `
      <div class="nic-policy-group">
        ${renderNicSecurityGridHtml(nic, idx, renderSettingLabelHtml)}
      </div>
    `;
  }

  return `
    <div class="nic-section-stack" style="gap:16px;">
      ${tabsHtml}
      ${bodyHtml}
    </div>
  `;
}

/* ============================================================================
 * Guided Add Network Adapter View (Compact Single WinUI Card + ComboBox Switch)
 * ============================================================================ */
function renderNicGuidedAddViewHtml(state, vm, running, renderSettingLabelHtml) {
  const form = state.nicAddForm;
  const macLocked = running;
  const vmGen = getVmGeneration(state, vm);
  const canUseLegacy = vmGen === 1 && !running;
  const legacyTooltip =
    '默认关闭，绝大多数系统请使用标准高速网卡。适合安装 XP 等老旧系统，或需要传统 BIOS PXE 引导的场景，不支持硬件加速。';
  const legacyReason = vmGen !== 1 ? '第 2 代虚拟机不支持旧版网卡' : running ? '关闭第 1 代虚拟机后可添加旧版网卡' : '';
  const macTooltip =
    '关闭时由地址池自动分配，开启后可手动指定 12 位十六进制静态 MAC 地址';
  const macReason = macLocked ? '关闭虚拟机后可设置静态 MAC 地址' : '';

  const activeSwitches = getActiveHostSwitches(state);
  const switchTooltip = '选择要连接的宿主机虚拟交换机，或设为“未连接”';

  const switchOptionsHtml =
    activeSwitches.length === 0
      ? `<option value="__disconnected__" selected>未连接</option>`
      : [
          ...activeSwitches.map(
            (sw) =>
              `<option value="${escapeDeviceHtml(sw.name)}" ${form.targetSwitch === sw.name ? 'selected' : ''}>${escapeDeviceHtml(sw.name)}</option>`
          ),
          `<option value="__disconnected__" ${form.targetSwitch === '__disconnected__' ? 'selected' : ''}>未连接</option>`
        ].join('');

  return `
    <div class="dev-stack">
      <div class="winui-card" style="margin-bottom:0;">
        <div class="winui-card-row">
          ${renderSettingLabelHtml('虚拟交换机', switchTooltip)}
          <select
            class="winui-select"
            id="nicAddSwitchSelect"
            style="width:240px;"
            ${activeSwitches.length === 0 ? 'disabled' : ''}
          >
            ${switchOptionsHtml}
          </select>
        </div>

        <div class="winui-card-row">
          <div style="${macLocked ? 'opacity:0.48;' : ''}">
            ${renderSettingLabelHtml('静态 MAC 地址', macTooltip, macReason)}
          </div>
          <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
            ${
              form.isStaticMac && !macLocked
                ? `<input type="text" class="winui-textbox" id="nicAddMacInput" style="width:158px;height:30px;font-family:Consolas,monospace;font-size:12.5px;" value="${escapeDeviceHtml(form.staticMac || '')}" placeholder="00:15:5D:01:2A:0E" />`
                : ''
            }
            <div
              class="winui-switch ${form.isStaticMac && !macLocked ? 'on' : ''} ${macLocked ? 'disabled is-locked' : ''}"
              id="nicAddStaticMacSwitch"
              data-custom-switch="true"
              role="switch"
              aria-checked="${form.isStaticMac && !macLocked}"
              aria-disabled="${macLocked}"
            >
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>

        <div class="winui-card-row">
          <div style="${!canUseLegacy ? 'opacity:0.48;' : ''}">
            ${renderSettingLabelHtml('旧版网卡', legacyTooltip, legacyReason, vmGen !== 1 ? 'hard' : 'action')}
          </div>
          <div
            class="winui-switch ${form.isLegacy && canUseLegacy ? 'on' : ''} ${!canUseLegacy ? 'disabled is-locked' : ''}"
            id="nicAddLegacySwitch"
            data-custom-switch="true"
            role="switch"
            aria-checked="${form.isLegacy && canUseLegacy}"
            aria-disabled="${!canUseLegacy}"
          >
            <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
          </div>
        </div>
      </div>
    </div>
  `;
}

function renderNicConnectionSectionHtml(nic, idx, running, renderSettingLabelHtml, renderTitleFirstKvItemHtml) {
  const macLocked = running;
  const macDesc = '由地址池自动分配，或手动指定 12 位十六进制静态 MAC 地址';

  const switchOptionsHtml = [
    `<option value="__disconnected__" ${!nic.isConnected ? 'selected' : ''}>未连接</option>`,
    ...activeSwitchesCatalog.map(
      (sw) =>
        `<option value="${escapeDeviceHtml(sw.name)}" ${nic.isConnected && nic.switchName === sw.name ? 'selected' : ''}>${escapeDeviceHtml(sw.name)}</option>`
    )
  ].join('');

  return `
    <div class="nic-section-stack">
      <div class="isa-grid-2x2">
        <div class="isa-card uniform-1row span-2">
          <div class="isa-card-row">
            ${renderSettingLabelHtml('虚拟交换机连接', '选择要接入的虚拟交换机，或设为“未连接”模拟拔掉网线')}
            <div style="display:flex;align-items:center;gap:10px;flex-shrink:0;">
              <select class="winui-select" data-nic-switch-select="${idx}" style="width:260px;">
                ${switchOptionsHtml}
              </select>
            </div>
          </div>
        </div>

        <div class="isa-card uniform-1row ${nic.isStaticMac ? '' : 'span-2'} ${macLocked ? 'is-disabled' : ''}">
          <div class="isa-card-row">
            ${renderSettingLabelHtml('MAC 地址分配', macDesc, macLocked ? '需要先关闭虚拟机' : '')}
            <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
              ${
                !nic.isStaticMac
                  ? `<span class="nic-mac-preview">${escapeDeviceHtml(formatNicMac(nic.macAddress))}</span>
                     <button class="dt-kv-head-copy" type="button" data-copy="${escapeDeviceHtml(formatNicMac(nic.macAddress))}" title="复制 MAC 地址"><span class="fi" style="font-size:11.5px;">&#xE8C8;</span></button>`
                  : ''
              }
              <div class="isa-pill-track inline-width" style="width:172px;">
                <button type="button" class="isa-pill-btn ${!nic.isStaticMac ? 'active' : ''}" data-nic-mac-mode="${idx}:dynamic" ${macLocked ? 'disabled' : ''}>动态</button>
                <button type="button" class="isa-pill-btn ${nic.isStaticMac ? 'active' : ''}" data-nic-mac-mode="${idx}:static" ${macLocked ? 'disabled' : ''}>静态</button>
              </div>
            </div>
          </div>
        </div>

        ${
          nic.isStaticMac
            ? `
              <div class="isa-card uniform-1row ${macLocked ? 'is-disabled' : ''}">
                <div class="isa-card-row">
                  ${renderSettingLabelHtml('静态 MAC', '格式 00:15:5D:XX:XX:XX', macLocked ? '需要先关闭虚拟机' : '')}
                  <div style="display:flex;align-items:center;gap:6px;flex-shrink:0;">
                    <input type="text" class="winui-textbox" data-nic-mac-input="${idx}" style="width:158px;font-family:Consolas,monospace;" value="${escapeDeviceHtml(formatNicMac(nic.macAddress))}" ${macLocked ? 'disabled' : ''} />
                    <button class="dt-kv-head-copy" type="button" data-copy="${escapeDeviceHtml(formatNicMac(nic.macAddress))}" title="复制 MAC 地址"><span class="fi" style="font-size:11.5px;">&#xE8C8;</span></button>
                  </div>
                </div>
              </div>
            `
            : ''
        }
      </div>

      ${renderNicIpKvGridHtml(nic, running, renderTitleFirstKvItemHtml)}
    </div>
  `;
}

function renderNicVlanSectionHtml(nic, idx, renderSettingLabelHtml) {
  return renderNicVlanGridHtml(nic, idx, renderSettingLabelHtml);
}

function renderNicBandwidthSectionHtml(nic, idx, renderSettingLabelHtml) {
  return renderNicBandwidthGridHtml(nic, idx, renderSettingLabelHtml);
}

function renderNicSecurityOffloadSectionHtml(nic, idx, renderSettingLabelHtml) {
  return renderNicSecurityGridHtml(nic, idx, renderSettingLabelHtml);
}

function renderNicCardHeaderHtml(nic, idx, opts = {}) {
  const { showPolicyBtn = false, readOnly = false } = opts;
  const expanded = nic.expanded === true;

  return `
    <div class="dev-b-head" data-nic-head-click="${idx}">
      <div class="tc-head-icon-box ${nic.isConnected ? '' : 'is-dimmed'}" style="width:38px;height:38px;font-size:17px;">
        <span class="fi">&#xE839;</span>
      </div>
      <div class="dev-b-identity">
        <div style="display:flex;align-items:center;gap:8px;min-width:0;flex-wrap:wrap;">
          <span class="dev-b-title">${escapeDeviceHtml(nic.name)}</span>
        </div>
      </div>
      <div class="dev-b-actions" data-stop-prop>
        ${
          showPolicyBtn
            ? `<button class="round-icon-btn" title="配置网卡" data-nic-open-policy="${idx}" type="button"><span class="fi fi-fluent" style="font-size:16px;">&#xF6AA;</span></button>`
            : ''
        }
        ${readOnly ? '<span class="host-exp-muted">只读</span>' : `<button class="round-icon-btn" title="移除网卡" data-nic-remove="${idx}" type="button">
          <span class="fi fi-fluent" style="font-size:16px;">&#xF60A;</span>
        </button>`}
        <button class="dev-b-chevron" type="button" aria-label="${expanded ? '收起详情' : '展开详情'}" data-nic-chevron="${idx}"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></button>
      </div>
    </div>
  `;
}

function isNicPolicyDirty(saved, draft) {
  if (!saved || !draft) return false;
  if (Boolean(saved.isConnected) !== Boolean(draft.isConnected)) return true;
  if (draft.isConnected && String(saved.switchName || '') !== String(draft.switchName || '')) return true;
  if (Boolean(saved.isStaticMac) !== Boolean(draft.isStaticMac)) return true;
  if (draft.isStaticMac) {
    const cleanSaved = String(saved.macAddress || '').replace(/[^0-9A-Fa-f]/g, '').toUpperCase();
    const cleanDraft = String(draft.macAddress || '').replace(/[^0-9A-Fa-f]/g, '').toUpperCase();
    if (cleanSaved !== cleanDraft) return true;
  }
  if (Number(saved.bandwidthLimitMbps || 0) !== Number(draft.bandwidthLimitMbps || 0)) return true;
  const savedVlan = saved.vlanMode || 'Off';
  const draftVlan = draft.vlanMode || 'Off';
  if (savedVlan !== draftVlan) return true;
  if (draftVlan === 'Access' && Number(saved.accessVlanId ?? 20) !== Number(draft.accessVlanId ?? 20)) return true;
  if (draftVlan === 'Trunk') {
    if (Number(saved.nativeVlanId ?? 1) !== Number(draft.nativeVlanId ?? 1)) return true;
    if (String(saved.trunkAllowedVlans || '').trim() !== String(draft.trunkAllowedVlans || '').trim()) return true;
  }
  if (draftVlan === 'Private') {
    const savedRole = saved.pvlanMode || 'Isolated';
    const draftRole = draft.pvlanMode || 'Isolated';
    if (savedRole !== draftRole) return true;
    if (Number(saved.pvlanPrimaryId ?? 100) !== Number(draft.pvlanPrimaryId ?? 100)) return true;
    if (draftRole !== 'Promiscuous' && Number(saved.pvlanSecondaryId ?? 101) !== Number(draft.pvlanSecondaryId ?? 101)) return true;
  }
  if (Boolean(saved.macSpoofing) !== Boolean(draft.macSpoofing)) return true;
  if (Boolean(saved.teamingAllowed) !== Boolean(draft.teamingAllowed)) return true;
  if (Boolean(saved.dhcpGuard) !== Boolean(draft.dhcpGuard)) return true;
  if (Boolean(saved.routerGuard) !== Boolean(draft.routerGuard)) return true;
  if ((saved.monitorMode || 'None') !== (draft.monitorMode || 'None')) return true;
  if (Number(saved.stormLimit || 0) !== Number(draft.stormLimit || 0)) return true;
  if (Boolean(saved.sriovEnabled) !== Boolean(draft.sriovEnabled)) return true;
  return false;
}

function validateNicPolicyConfig(target, state, vm, showNotice, rerender) {
  if (!target) return true;
  if (!vm?.running && target.isStaticMac) {
    const cleanMac = String(target.macAddress || '').replace(/[^0-9A-Fa-f]/g, '');
    if (cleanMac.length !== 12) {
      if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'connection') {
        state.nicPolicyTab = 'connection';
        rerender();
      }
      showNotice('静态 MAC 地址须为 12 位十六进制字符（如 00:15:5D:01:2A:0B）');
      return false;
    }
    target.macAddress = formatNicMac(cleanMac);
  }
  if (target.vlanMode === 'Trunk') {
    const trunkErr = validateTrunkVlanList(target.trunkAllowedVlans);
    if (trunkErr) {
      if (state.nicMode === 'policy' && normalizeNicPolicyTab(state.nicPolicyTab) !== 'vlan') {
        state.nicPolicyTab = 'vlan';
        rerender();
      }
      showNotice(trunkErr);
      return false;
    }
  }
  return true;
}

export function renderNetworkWorkbench(host, ctx) {
  const {
    state,
    vm,
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    renderDashboardSummary,
    showNotice,
    onLayoutNeeded,
    bindHostControls,
    notifyParentNicState
  } = ctx;

  activeSwitchesCatalog = ctx.isLive ? (ctx.AVAILABLE_VSWITCHES || []) : AVAILABLE_VSWITCHES;

  const rerender = () => {
    if (!ctx.isLive) syncVmAdaptersFromNetworkState(state, vm);
    renderNetworkWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    notifyParentNicState?.();
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  const isLiveReadOnly = Boolean(ctx.isLive && !ctx.serverAdapter);

  if (ctx.isLive) {
    const prevList = (state.networkAdaptersByVm || {})[vm.id] || [];
    const prevState = new Map(prevList.map((a) => [String(a.deviceId || a.id || ''), { expanded: a.expanded, activeSubTab: a.activeSubTab }]));
    (state.networkAdaptersByVm ||= {})[vm.id] = (Array.isArray(vm.adapters) ? vm.adapters : []).map((a, idx) => {
      const ui = createNicAdapterState(a, idx);
      const key = String(a.deviceId || a.id || ui.id || '');
      const keep = prevState.get(key);
      const extExpanded = isLiveReadOnly ? Boolean(state?.liveExpandedNic?.[`${vm.id}/${key}`]) : false;
      return {
        ...ui,
        id: key || ui.id,
        deviceId: a.deviceId || key || '',
        switchId: a.switchId || '',
        expanded: extExpanded || keep?.expanded || false,
        activeSubTab: keep?.activeSubTab || ui.activeSubTab || 'connection',
        _raw: a._raw
      };
    });
  }
  const adapters = ensureNetworkState(state, vm);
  if (!ctx.isLive) syncVmAdaptersFromNetworkState(state, vm);
  ctx.setPageTabsTrailingAction?.('', null);
  const running = Boolean(vm.running);
  const variant = isLiveReadOnly ? 'unified' : (state.nicVariant || 'unified'); // 'unified' | 'inline-converged' | 'pill-tabs' | 'legacy'

  const parseTrunkVlanList = (raw) => {
    const ids = new Set();
    String(raw || '').split(/[,，\s]+/).forEach((tok) => {
      const t = tok.trim();
      if (!t) return;
      const range = t.match(/^(\d+)-(\d+)$/);
      if (range) {
        const a = Number(range[1]);
        const b = Number(range[2]);
        for (let i = Math.min(a, b); i <= Math.min(4094, Math.max(a, b)); i++) {
          if (i >= 1 && i <= 4094) ids.add(i);
        }
      } else if (/^\d+$/.test(t)) {
        const n = Number(t);
        if (n >= 1 && n <= 4094) ids.add(n);
      }
    });
    return Array.from(ids).sort((a, b) => a - b);
  };

  const applyLiveNicPolicy = async (savedNic, draftNic) => {
    const activeSwitches = getActiveHostSwitches(state);
    let workingNic = savedNic;
    const findSwitchIdByName = (name) => {
      const sw = activeSwitches.find((s) => s.name === name);
      return sw?.id || null;
    };
    const nextConnId = draftNic.isConnected
      ? (findSwitchIdByName(draftNic.switchName) || (draftNic.switchName === savedNic.switchName ? savedNic.switchId : null) || null)
      : null;
    const connChanged = Boolean(savedNic.isConnected) !== Boolean(draftNic.isConnected) || (draftNic.isConnected && savedNic.switchName !== draftNic.switchName);
    const macChanged = Boolean(savedNic.isStaticMac) !== Boolean(draftNic.isStaticMac) ||
      (draftNic.isStaticMac && formatNicMac(savedNic.macAddress) !== formatNicMac(draftNic.macAddress));

    const refreshCurrentHandle = async () => {
      await ctx.refreshVm?.(vm.id);
      const updated = (vm.adapters || []).find((a) => (a.deviceId || a.id) === (savedNic.deviceId || savedNic.id));
      if (updated) workingNic = updated;
    };

    if (connChanged) {
      if (draftNic.isConnected && !nextConnId) {
        throw new Error('未找到目标虚拟交换机，请刷新后重试');
      }
      await ctx.serverAdapter.updateNetworkConnection(vm.id, workingNic, nextConnId);
      await refreshCurrentHandle();
    }
    if (macChanged && !vm.running) {
      const nextMac = draftNic.isStaticMac ? formatNicMac(draftNic.macAddress) : '';
      await ctx.serverAdapter.setAdapterMacAddress(vm.id, workingNic, nextMac);
      await refreshCurrentHandle();
    }

    const propVals = {};
    const vlanProps = [];
    const bandwidthProps = [];
    const securityProps = [];

    if ((savedNic.vlanMode || 'Off') !== (draftNic.vlanMode || 'Off')) {
      propVals.VlanMode = draftNic.vlanMode || 'Off';
      vlanProps.push('VlanMode');
    }
    if (Number(savedNic.accessVlanId || 0) !== Number(draftNic.accessVlanId || 0) || (draftNic.vlanMode === 'Access' && vlanProps.includes('VlanMode'))) {
      propVals.AccessVlanId = Number(draftNic.accessVlanId || 0);
      if (!vlanProps.includes('AccessVlanId')) vlanProps.push('AccessVlanId');
    }
    if (Number(savedNic.nativeVlanId || 0) !== Number(draftNic.nativeVlanId || 0) || (draftNic.vlanMode === 'Trunk' && vlanProps.includes('VlanMode'))) {
      propVals.NativeVlanId = Number(draftNic.nativeVlanId || 1);
      if (!vlanProps.includes('NativeVlanId')) vlanProps.push('NativeVlanId');
    }
    if (String(savedNic.trunkAllowedVlans || '') !== String(draftNic.trunkAllowedVlans || '') || (draftNic.vlanMode === 'Trunk' && vlanProps.includes('VlanMode'))) {
      propVals.TrunkAllowedVlanIds = parseTrunkVlanList(draftNic.trunkAllowedVlans);
      if (!vlanProps.includes('TrunkAllowedVlanIds')) vlanProps.push('TrunkAllowedVlanIds');
    }
    if ((savedNic.pvlanMode || 'Isolated') !== (draftNic.pvlanMode || 'Isolated') || (draftNic.vlanMode === 'Private' && vlanProps.includes('VlanMode'))) {
      propVals.PvlanMode = draftNic.pvlanMode || 'Isolated';
      if (!vlanProps.includes('PvlanMode')) vlanProps.push('PvlanMode');
    }
    if (Number(savedNic.pvlanPrimaryId || 0) !== Number(draftNic.pvlanPrimaryId || 0)) {
      propVals.PvlanPrimaryId = Number(draftNic.pvlanPrimaryId || 0);
      if (!vlanProps.includes('PvlanPrimaryId')) vlanProps.push('PvlanPrimaryId');
    }
    if (Number(savedNic.pvlanSecondaryId || 0) !== Number(draftNic.pvlanSecondaryId || 0)) {
      propVals.PvlanSecondaryId = Number(draftNic.pvlanSecondaryId || 0);
      if (!vlanProps.includes('PvlanSecondaryId')) vlanProps.push('PvlanSecondaryId');
    }

    const prevBps = Math.round(Number(savedNic.bandwidthLimitMbps || 0) * 1_000_000);
    const nextBps = Math.round(Number(draftNic.bandwidthLimitMbps || 0) * 1_000_000);
    if (prevBps !== nextBps) {
      propVals.BandwidthLimitBitsPerSecond = nextBps;
      bandwidthProps.push('BandwidthLimitBitsPerSecond');
    }

    const secChecks = [
      ['macSpoofing', 'MacSpoofingAllowed', Boolean(draftNic.macSpoofing)],
      ['teamingAllowed', 'TeamingAllowed', Boolean(draftNic.teamingAllowed)],
      ['dhcpGuard', 'DhcpGuardEnabled', Boolean(draftNic.dhcpGuard)],
      ['routerGuard', 'RouterGuardEnabled', Boolean(draftNic.routerGuard)],
      ['monitorMode', 'MonitorMode', draftNic.monitorMode || 'None'],
      ['stormLimit', 'StormLimit', Number(draftNic.stormLimit || 0)],
      ['sriovEnabled', 'SriovEnabled', Boolean(draftNic.sriovEnabled)]
    ];
    for (const [uiKey, coreProp, nextVal] of secChecks) {
      if (savedNic[uiKey] !== draftNic[uiKey]) {
        propVals[coreProp] = nextVal;
        securityProps.push(coreProp);
      }
    }

    const prevAdaptersRef = vm.adapters;
    if (vlanProps.length > 0 || bandwidthProps.length > 0 || securityProps.length > 0) {
      await ctx.serverAdapter.applyAdapterPolicy(vm.id, workingNic, propVals, { vlanProps, bandwidthProps, securityProps });
    }
    if (vm.adapters === prevAdaptersRef) {
      await ctx.refreshVm?.(vm.id);
    }
  };

  // =========================================================================
  // Old Legacy View Reference (5 Vertical Cards + 6 Apply Buttons)
  // =========================================================================
  if (variant === 'legacy') {
    const adapter = adapters[0] || {
      name: '网络适配器',
      isConnected: true,
      switchName: 'Default Switch',
      macAddress: '00155D012A0B'
    };
    const vlanMode = state.netVlanMode || 'Access';
    let vlanExtraRows = '';
    if (vlanMode === 'Access') {
      vlanExtraRows = `
        <div class="winui-card-row">
          ${renderSettingLabelHtml('VLAN ID', '0 表示不标记')}
          <input type="number" class="winui-textbox" style="width:180px;" value="0" />
        </div>
      `;
    } else if (vlanMode === 'Trunk') {
      vlanExtraRows = `
        <div class="winui-card-row">
          ${renderSettingLabelHtml('Native VLAN ID', null)}
          <input type="number" class="winui-textbox" style="width:180px;" value="1" />
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml('允许的 VLAN', '如 1-100,200')}
          <input type="text" class="winui-textbox" style="width:220px;" value="1-100" />
        </div>
      `;
    } else {
      vlanExtraRows = `
        <div class="winui-card-row">
          ${renderSettingLabelHtml('PVLAN 角色', null)}
          <select class="winui-select" style="width:180px;"><option>隔离</option><option>团体</option><option>混杂</option></select>
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml('主 VLAN ID', null)}
          <input type="number" class="winui-textbox" style="width:180px;" value="10" />
        </div>
        <div class="winui-card-row">
          ${renderSettingLabelHtml('辅助 VLAN ID', '混杂模式可填辅助列表，如 20-30')}
          <input type="text" class="winui-textbox" style="width:220px;" value="20" />
        </div>
      `;
    }

    host.innerHTML = `
      <div style="padding:8px 24px 24px 24px;display:flex;flex-direction:column;gap:16px;">
        <div style="display:flex;gap:8px;">
          <button class="winui-btn" id="legacyAddNicBtn" type="button">添加网卡</button>
          <button class="winui-btn" type="button">刷新</button>
        </div>

        <div class="winui-expander expanded">
          <div class="winui-expander-header">
            <span style="font-size:15px;">${escapeDeviceHtml(adapter.name)}</span>
            <span class="fi winui-expander-chevron">&#xE70E;</span>
          </div>
          <div class="winui-expander-body">
            <div class="settings-section-title">基本连接</div>
            <div class="winui-card">
              <div class="winui-card-row">
                ${renderSettingLabelHtml('连接', null)}
                <div class="winui-switch on" data-on-text="已连接" data-off-text="已断开">
                  <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
                  <span class="switch-state-label">已连接</span>
                </div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('虚拟交换机', null)}
                <div style="display:flex;gap:8px;">
                  <select class="winui-select" style="width:200px;">
                    <option selected>Default Switch</option>
                    <option>External vSwitch</option>
                  </select>
                  <button class="winui-btn" type="button">应用</button>
                </div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('MAC 地址', '手动指定静态 MAC 或留空恢复自动分配', running ? '需要先关闭虚拟机' : '')}
                <div style="display:flex;gap:8px;">
                  <input type="text" class="winui-textbox" style="width:180px;" value="${escapeDeviceHtml(adapter.macAddress)}" ${running ? 'disabled' : ''} />
                  <button class="winui-btn" ${running ? 'disabled' : ''} type="button">应用</button>
                  <button class="winui-btn" type="button">复制</button>
                </div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('IP 地址', null)}
                <div>${running ? `<button class="winui-btn" type="button">${escapeDeviceHtml(vm.ipWhenRunning)}  复制</button>` : `<span style="opacity:0.6;">暂无 IP 地址</span>`}</div>
              </div>
            </div>

            <div class="winui-card">
              <div class="winui-card-row">
                ${renderSettingLabelHtml('VLAN 隔离', null)}
                <select class="winui-select" id="netVlanModeSelect" style="width:180px;">
                  <option value="Access" ${vlanMode === 'Access' ? 'selected' : ''}>Access</option>
                  <option value="Trunk" ${vlanMode === 'Trunk' ? 'selected' : ''}>Trunk</option>
                  <option value="PrivateVlan" ${vlanMode === 'PrivateVlan' ? 'selected' : ''}>Private VLAN</option>
                </select>
              </div>
              ${vlanExtraRows}
              <div class="winui-card-row">
                <span></span>
                <button class="winui-btn" type="button">应用</button>
              </div>
            </div>

            <div class="winui-card">
              <div class="winui-card-row">
                ${renderSettingLabelHtml('最低带宽', 'Mbit/s，0 表示不保留')}
                <input type="text" class="winui-textbox" style="width:160px;" value="0" />
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('最高带宽', 'Mbit/s，0 表示不限速')}
                <input type="text" class="winui-textbox" style="width:160px;" value="0" />
              </div>
              <div class="winui-card-row">
                <span></span>
                <button class="winui-btn" type="button">应用</button>
              </div>
            </div>

            <div class="winui-card">
              <div class="winui-card-row">
                ${renderSettingLabelHtml('MAC 地址欺骗', null)}
                <div class="winui-switch"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('DHCP 防护', null)}
                <div class="winui-switch"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('路由器通告防护', null)}
                <div class="winui-switch"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('允许网卡组队', null)}
                <div class="winui-switch"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('端口镜像', null)}
                <select class="winui-select" style="width:140px;"><option>禁用</option><option>源端口</option><option>目标端口</option></select>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('风暴限制', '0 表示不限')}
                <input type="number" class="winui-textbox" style="width:140px;" value="0" />
              </div>
              <div class="winui-card-row">
                <span></span>
                <button class="winui-btn" type="button">应用</button>
              </div>
            </div>

            <div class="winui-card">
              <div class="winui-card-row">
                ${renderSettingLabelHtml('虚拟机队列 VMQ', null)}
                <div class="winui-switch on"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('SR-IOV', '为虚拟机直通物理网卡硬件通道')}
                <div class="winui-switch"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
              </div>
              <div class="winui-card-row">
                ${renderSettingLabelHtml('IPsec 任务卸载', null)}
                <div class="winui-switch on"><div class="winui-switch-track"><div class="winui-switch-thumb"></div></div></div>
              </div>
              <div class="winui-card-row">
                <span></span>
                <button class="winui-btn" type="button">应用</button>
              </div>
            </div>

            <button class="winui-btn" type="button">移除网卡</button>
          </div>
        </div>
      </div>
    `;

    host.querySelector('#netVlanModeSelect')?.addEventListener('change', (e) => {
      state.netVlanMode = e.target.value;
      rerender();
    });
    return;
  }

  // =========================================================================
  // Guided Add Network Adapter Sub-View (Like GPU Add & Storage Add)
  // =========================================================================
  if (state.nicMode === 'add') {
    ctx.setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="nicAddCancelBtn" type="button">返回</button><button class="winui-btn accent" id="nicAddConfirmBtn" type="button">添加</button>`,
      null
    );
    host.innerHTML = renderNicGuidedAddViewHtml(state, vm, running, renderSettingLabelHtml);
    bindNicEvents(host, adapters, state, vm, rerender, renderDashboardSummary, showNotice, null, ctx);
    return;
  }

  // =========================================================================
  // 1-Screen Converged Port Policy Sub-View (Variant A: 'unified' -> 'policy')
  // =========================================================================
  if (variant === 'unified' && (state.nicMode === 'policy' || state.nicMode === 'edit')) {
    let targetIdx = adapters.findIndex((a) => a.id === state.nicEditTargetId);
    if (targetIdx < 0) targetIdx = 0;
    const savedNic = adapters[targetIdx];
    if (!savedNic) {
      state.nicPolicyDraft = null;
      state.nicPolicyDraftVmId = null;
      state.nicMode = 'list';
      rerender();
      return;
    }

    if (!state.nicPolicyDraft || state.nicPolicyDraftVmId !== vm.id || state.nicPolicyDraft.id !== savedNic.id) {
      state.nicPolicyDraft = structuredClone(savedNic);
      state.nicPolicyDraftVmId = vm.id;
    }
    const draftNic = state.nicPolicyDraft;
    const policyDirty = isNicPolicyDirty(savedNic, draftNic);

    const policyIconOverrides = {
      security: state.nicAdvIcon,
      securityLabel: state.nicAdvLabel
    };

    host.innerHTML = `
      <div class="dev-stack">
        ${renderNicOneScreenConvergedEditorHtml(
          draftNic,
          targetIdx,
          running,
          renderSettingLabelHtml,
          state.nicPolicyTab || 'connection',
          `
            <button class="winui-btn" id="nicSubviewBackBtn" type="button">返回</button>
            <button class="winui-btn accent" id="nicSubviewApplyBtn" type="button" ${policyDirty ? '' : 'disabled'}>应用</button>
          `,
          policyIconOverrides,
          { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction: ctx.setPageTabsTrailingAction }
        )}
      </div>
    `;

    const syncPolicyApplyBtn = () => {
      const applyBtn = document.getElementById('nicSubviewApplyBtn') || host.querySelector('#nicSubviewApplyBtn');
      if (applyBtn) applyBtn.disabled = !isNicPolicyDirty(savedNic, draftNic);
    };

    const workingAdapters = adapters.map((a, i) => (i === targetIdx ? draftNic : a));
    bindNicEvents(host, workingAdapters, state, vm, rerender, renderDashboardSummary, showNotice, syncPolicyApplyBtn, ctx);

    (document.getElementById('nicSubviewApplyBtn') || host.querySelector('#nicSubviewApplyBtn'))?.addEventListener('click', async () => {
      if (!validateNicPolicyConfig(draftNic, state, vm, showNotice, rerender)) return;
      if (ctx.isLive && ctx.serverAdapter) {
        const applyBtn = document.getElementById('nicSubviewApplyBtn') || host.querySelector('#nicSubviewApplyBtn');
        if (applyBtn) applyBtn.disabled = true;
        try {
          await applyLiveNicPolicy(savedNic, draftNic);
          state.nicPolicyDraft = null;
          state.nicPolicyDraftVmId = null;
          rerender();
          showNotice(`已应用“${savedNic.name || '网络适配器'}”端口策略`);
        } catch (err) {
          if (applyBtn) applyBtn.disabled = false;
          showNotice(err?.message || '应用网卡策略失败', 'error');
        }
        return;
      }
      Object.assign(savedNic, structuredClone(draftNic));
      state.nicPolicyDraft = structuredClone(savedNic);
      state.nicPolicyDraftVmId = vm.id;
      renderDashboardSummary?.();
      showNotice(`已应用“${savedNic.name || '网络适配器'}”端口策略`);
      rerender();
    });

    (document.getElementById('nicSubviewBackBtn') || host.querySelector('#nicSubviewBackBtn'))?.addEventListener('click', () => {
      state.nicPolicyDraft = null;
      state.nicPolicyDraftVmId = null;
      state.nicMode = 'list';
      renderDashboardSummary?.();
      rerender();
    });
    return;
  }

  state.nicPolicyDraft = null;
  state.nicPolicyDraftVmId = null;

  // =========================================================================
  // List View for Variant A (Unified Read-Only List), Variant B (Inline 1-Screen), Variant C (4 Pill Tabs)
  // =========================================================================
  let cardsHtml = '';
  if (adapters.length === 0) {
    cardsHtml = isLiveReadOnly
      ? `<div class="dev-b-card"><div class="dev-b-body"><span class="host-exp-muted">此虚拟机暂未配置网络适配器</span></div></div>`
      : renderNicAddRowCardHtml(true);
  } else {
    cardsHtml = adapters
      .map((nic, idx) => {
        const expanded = nic.expanded === true;

        if (variant === 'unified') {
          // 方案 A（主推）：心智对齐显卡与存储 —— 纯净只读 KV 砖块列表 + 点齿轮进一屏端口策略
          const bodyHtml = expanded
            ? `
              <div class="dev-b-body">
                ${renderNicReadOnlyKvBodyHtml(nic, running, renderTitleFirstKvItemHtml)}
              </div>
            `
            : '';

          return `
            <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
              ${renderNicCardHeaderHtml(nic, idx, { showPolicyBtn: !isLiveReadOnly, readOnly: isLiveReadOnly })}
              ${bodyHtml}
            </div>
          `;
        }

        let bodyHtml = '';
        if (expanded) {
          if (variant === 'inline-converged') {
            // 方案 B：列表卡片内直接展开一屏芯片化策略（免跳子页）
            bodyHtml = `
              <div class="dev-b-body nic-card-body">
                ${renderNicIpKvGridHtml(nic, running, renderTitleFirstKvItemHtml)}
                ${renderNicOneScreenConvergedEditorHtml(
                  nic,
                  idx,
                  running,
                  renderSettingLabelHtml,
                  state.nicPolicyTab || 'connection',
                  '',
                  { security: state.nicAdvIcon, securityLabel: state.nicAdvLabel }
                )}
                <div class="compute-rect-actions" style="margin-top:2px;">
                  <button class="winui-btn-secondary" data-nic-revert="${idx}" type="button">恢复默认</button>
                  <button class="winui-btn-accent" data-nic-apply="${idx}" type="button">应用修改</button>
                </div>
              </div>
            `;
          } else {
            // 方案 C：卡片内 4 段胶囊分栏 + 单一应用栏
            const activeTab = nic.activeSubTab || 'connection';
            const subTabs = [
              { id: 'connection', label: '连接与地址' },
              { id: 'vlan', label: 'VLAN 隔离' },
              { id: 'bandwidth', label: '带宽与限流' },
              { id: 'security', label: '端口策略' }
            ];
            let tabContent = '';
            if (activeTab === 'connection') {
              tabContent = renderNicConnectionSectionHtml(nic, idx, running, renderSettingLabelHtml, renderTitleFirstKvItemHtml);
            } else if (activeTab === 'vlan') {
              tabContent = renderNicVlanSectionHtml(nic, idx, renderSettingLabelHtml);
            } else if (activeTab === 'bandwidth') {
              tabContent = renderNicBandwidthSectionHtml(nic, idx, renderSettingLabelHtml);
            } else {
              tabContent = renderNicSecurityOffloadSectionHtml(nic, idx, renderSettingLabelHtml);
            }

            bodyHtml = `
              <div class="dev-b-body nic-card-body">
                <div class="isa-pill-track cols-4" role="tablist">
                  ${subTabs
                    .map(
                      (t) =>
                        `<button type="button" class="isa-pill-btn ${activeTab === t.id ? 'active' : ''}" data-nic-subtab="${idx}:${t.id}">${t.label}</button>`
                    )
                    .join('')}
                </div>
                ${tabContent}
                <div class="compute-rect-actions" style="margin-top:2px;">
                  <button class="winui-btn-secondary" data-nic-revert="${idx}" type="button">撤销</button>
                  <button class="winui-btn-accent" data-nic-apply="${idx}" type="button">应用</button>
                </div>
              </div>
            `;
          }
        }

        return `
          <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
            ${renderNicCardHeaderHtml(nic, idx, { showPolicyBtn: false })}
            ${bodyHtml}
          </div>
        `;
      })
      .join('');
  }

  host.innerHTML = `
    <div class="dev-stack">
      <div style="display:flex;flex-direction:column;gap:10px;">
        ${!isLiveReadOnly && adapters.length > 0 ? renderNicAddRowCardHtml(false) : ''}
        ${cardsHtml}
      </div>
    </div>
  `;

  bindNicEvents(host, adapters, state, vm, rerender, renderDashboardSummary, showNotice, null, ctx);
  if (typeof requestAnimationFrame === 'function') {
    requestAnimationFrame(() => onLayoutNeeded?.());
  }
}

function bindNicEvents(host, adapters, state, vm, rerender, renderDashboardSummary, showNotice, onDraftMutate = null, ctx = {}) {
  host.querySelectorAll?.('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });

  host.querySelectorAll?.('[data-nic-head-click]').forEach((hdr) => {
    hdr.addEventListener('click', () => {
      const idx = Number(hdr.getAttribute('data-nic-head-click'));
      const target = adapters[idx];
      if (!target) return;
      target.expanded = !target.expanded;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-chevron]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const idx = Number(btn.getAttribute('data-nic-chevron'));
      const target = adapters[idx];
      if (!target) return;
      target.expanded = !target.expanded;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-open-policy]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-nic-open-policy'));
      const target = adapters[idx];
      if (!target) return;
      state.nicEditTargetId = target.id;
      state.nicPolicyDraft = structuredClone(target);
      state.nicPolicyDraftVmId = vm.id;
      state.nicPolicyTab = 'connection';
      state.nicMode = 'policy';
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-policy-tab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const nextTab = btn.getAttribute('data-nic-policy-tab');
      if (!nextTab) return;
      state.nicPolicyTab = normalizeNicPolicyTab(nextTab);
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-switch-select]').forEach((sel) => {
    sel.addEventListener('change', async (e) => {
      const idx = Number(sel.getAttribute('data-nic-switch-select'));
      const target = adapters[idx];
      if (!target) return;
      const val = e.target.value;
      if (ctx.isLive && ctx.serverAdapter && state.nicMode !== 'policy') {
        try {
          const activeSwitches = getActiveHostSwitches(state);
          const nextSw = val === '__disconnected__' ? null : activeSwitches.find((s) => s.name === val);
          const nextSwitchId = val === '__disconnected__' ? null : (nextSw?.id || (target.switchName === val ? target.switchId : null) || null);
          if (val !== '__disconnected__' && !nextSwitchId) {
            showNotice('未找到目标虚拟交换机，请刷新后重试', 'error');
            rerender();
            return;
          }
          await ctx.serverAdapter.updateNetworkConnection(vm.id, target, nextSwitchId);
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(val === '__disconnected__' ? `已断开“${target.name}”的虚拟网线连接` : `“${target.name}”已连接到 ${val}`);
        } catch (err) {
          showNotice(err?.message || '修改虚拟交换机连接失败', 'error');
          rerender();
        }
        return;
      }
      if (val === '__disconnected__') {
        target.isConnected = false;
        if (state.nicMode !== 'policy') {
          showNotice(`已断开“${target.name}”的虚拟网线连接`);
        }
      } else {
        target.isConnected = true;
        target.switchName = val;
        if (!ctx.isLive && (!target.ipv4 || target.ipv4.length === 0)) {
          target.ipv4 = val.includes('External') ? ['192.168.1.128'] : ['172.24.118.94'];
          target.ipv6 = ['fe80::215:5dff:fe01:2a0b'];
        }
        if (state.nicMode !== 'policy') {
          showNotice(`“${target.name}”已连接到 ${val}`);
        }
      }
      if (!ctx.isLive) renderDashboardSummary?.();
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-subtab]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, tabId] = (btn.getAttribute('data-nic-subtab') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !tabId) return;
      target.activeSubTab = tabId;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-mac-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      if (btn.disabled) return;
      const [idxStr, mode] = (btn.getAttribute('data-nic-mac-mode') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target) return;
      target.isStaticMac = mode === 'static';
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-static-mac-toggle]').forEach((sw) => {
    sw.addEventListener('click', () => {
      if (vm?.running || sw.classList.contains('disabled')) return;
      const idx = Number(sw.getAttribute('data-nic-static-mac-toggle'));
      const target = adapters[idx];
      if (!target) return;
      target.isStaticMac = !target.isStaticMac;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-mac-input]').forEach((inp) => {
    inp.addEventListener('input', (e) => {
      const idx = Number(inp.getAttribute('data-nic-mac-input'));
      const target = adapters[idx];
      if (target) {
        target.macAddress = e.target.value;
        onDraftMutate?.();
      }
    });
    inp.addEventListener('change', (e) => {
      const idx = Number(inp.getAttribute('data-nic-mac-input'));
      const target = adapters[idx];
      if (!target) return;
      const cleanMac = String(e.target.value || '').replace(/[^0-9A-Fa-f]/g, '');
      if (cleanMac.length === 12) {
        const formatted = formatNicMac(cleanMac);
        target.macAddress = formatted;
        e.target.value = formatted;
        e.target.closest('.isa-card-row')?.querySelector('[data-copy]')?.setAttribute('data-copy', formatted);
        onDraftMutate?.();
      }
    });
  });

  host.querySelectorAll('[data-nic-vlan-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, mode] = (btn.getAttribute('data-nic-vlan-mode') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !mode) return;
      target.vlanMode = mode;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-pvlan-role]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, role] = (btn.getAttribute('data-nic-pvlan-role') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !role) return;
      target.pvlanMode = role;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-field]').forEach((inp) => {
    inp.addEventListener('input', (e) => {
      const [idxStr, field] = (inp.getAttribute('data-nic-field') || '').split(':');
      const idx = Number(idxStr);
      const target = adapters[idx];
      if (!target || !field) return;
      target[field] = inp.type === 'number' ? Number(e.target.value) || 0 : e.target.value;

      if (field === 'trunkAllowedVlans') {
        const warnHost = host.querySelector(`[data-nic-vlan-warn="${idx}"]`);
        if (warnHost) {
          const html = buildNicVlanContextInfobarHtml(target);
          warnHost.innerHTML = html;
          warnHost.hidden = !html;
        }
      }
      onDraftMutate?.();
    });
  });

  const updateNicSliderVisual = (keyStr, rawVal, min, max, syncInput = true) => {
    const [idxStr, field] = (keyStr || '').split(':');
    const target = adapters[Number(idxStr)];
    if (!target || !field) return;
    const clamped = Math.max(min, Math.min(max, parseInt(rawVal || '0', 10) || min));
    target[field] = clamped;
    const ratio = (clamped - min) / Math.max(1, max - min);
    const sliderEl = host.querySelector(`[data-nic-slider="${keyStr}"]`);
    if (sliderEl) {
      sliderEl.style.setProperty('--energy-ratio', ratio.toFixed(4));
      sliderEl.setAttribute('aria-valuenow', String(clamped));
    }
    const tipEl = host.querySelector(`[data-nic-slider-tooltip="${keyStr}"]`);
    if (tipEl) tipEl.textContent = `VLAN ${clamped}`;
    if (syncInput) {
      const inpEl = host.querySelector(`[data-nic-slider-input="${keyStr}"]`);
      if (inpEl) {
        inpEl.value = String(clamped);
        inpEl.style.width = `${Math.max(1.8, String(clamped).length + 0.5)}ch`;
      }
    }
    onDraftMutate?.();
  };

  host.querySelectorAll('[data-nic-slider]').forEach((sliderEl) => {
    const keyStr = sliderEl.getAttribute('data-nic-slider');
    const min = Number(sliderEl.getAttribute('data-min')) || 1;
    const max = Number(sliderEl.getAttribute('data-max')) || 4094;
    const thumbEl = sliderEl.querySelector('.winui-energy-thumb');
    let dragging = false;
    let grabOffsetPx = 0;

    const updateFromClientX = (clientX) => {
      const rect = sliderEl.getBoundingClientRect();
      const thumbW = thumbEl ? thumbEl.offsetWidth : 24;
      const usableW = Math.max(1, rect.width - thumbW);
      const x = clientX - rect.left - grabOffsetPx;
      const r = Math.max(0, Math.min(1, x / usableW));
      const next = Math.round(min + r * (max - min));
      updateNicSliderVisual(keyStr, next, min, max, true);
    };

    sliderEl.addEventListener('pointerdown', (e) => {
      if (e.button !== 0 || sliderEl.classList.contains('is-disabled')) return;
      e.preventDefault();
      dragging = true;
      sliderEl.classList.add('is-dragging');
      const thumbRect = thumbEl?.getBoundingClientRect();
      if (thumbRect && e.clientX >= thumbRect.left && e.clientX <= thumbRect.right) {
        grabOffsetPx = e.clientX - thumbRect.left;
      } else {
        grabOffsetPx = (thumbEl ? thumbEl.offsetWidth : 24) / 2;
        updateFromClientX(e.clientX);
      }
      sliderEl.setPointerCapture(e.pointerId);
    });
    sliderEl.addEventListener('pointermove', (e) => {
      if (!dragging) return;
      updateFromClientX(e.clientX);
    });
    const endDrag = (e) => {
      if (!dragging) return;
      dragging = false;
      sliderEl.classList.remove('is-dragging');
      try {
        sliderEl.releasePointerCapture(e.pointerId);
      } catch {}
    };
    sliderEl.addEventListener('pointerup', endDrag);
    sliderEl.addEventListener('pointercancel', endDrag);

    sliderEl.addEventListener('keydown', (e) => {
      const cur = Number(sliderEl.getAttribute('aria-valuenow')) || min;
      let delta = 0;
      if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') delta = -1;
      else if (e.key === 'ArrowRight' || e.key === 'ArrowUp') delta = 1;
      else if (e.key === 'PageDown') delta = -10;
      else if (e.key === 'PageUp') delta = 10;
      else if (e.key === 'Home') {
        e.preventDefault();
        updateNicSliderVisual(keyStr, min, min, max, true);
        return;
      } else if (e.key === 'End') {
        e.preventDefault();
        updateNicSliderVisual(keyStr, max, min, max, true);
        return;
      }
      if (delta !== 0) {
        e.preventDefault();
        updateNicSliderVisual(keyStr, cur + delta, min, max, true);
      }
    });
  });

  host.querySelectorAll('[data-nic-slider-input]').forEach((inp) => {
    const keyStr = inp.getAttribute('data-nic-slider-input');
    const sliderEl = host.querySelector(`[data-nic-slider="${keyStr}"]`);
    const min = Number(sliderEl?.getAttribute('data-min')) || 1;
    const max = Number(sliderEl?.getAttribute('data-max')) || 4094;
    inp.addEventListener('input', () => {
      inp.style.width = `${Math.max(1.8, (inp.value || '0').length + 0.5)}ch`;
      const parsed = parseInt(inp.value.trim(), 10);
      if (!Number.isNaN(parsed)) {
        updateNicSliderVisual(keyStr, parsed, min, max, false);
      }
    });
    inp.addEventListener('change', () => {
      const parsed = parseInt(inp.value.trim(), 10);
      updateNicSliderVisual(keyStr, Number.isNaN(parsed) ? min : parsed, min, max, true);
    });
  });

  host.querySelectorAll('[data-nic-stepped-card]').forEach((cardEl) => {
    const [idxStr, field] = (cardEl.getAttribute('data-nic-stepped-card') || '').split(':');
    const idx = Number(idxStr);
    const target = adapters[idx];
    const spec = NIC_STEPPED_SLIDER_SPECS[field];
    if (!target || !spec) return;
    const sliderEl = cardEl.querySelector(`#nicSteppedSlider-${field}-${idx}`);
    const tipEl = cardEl.querySelector(`#nicSteppedTooltip-${field}-${idx}`);
    const inpEl = cardEl.querySelector(`[data-nic-stepped-input="${idx}:${field}"]`);

    const syncSteppedVisual = (rawVal, syncInput = true) => {
      const { val, tooltipText } = formatNicSteppedSliderDisplay(field, rawVal);
      target[field] = val;
      if (sliderEl) {
        const stopPos = getSteppedStopPos(spec.stops, val);
        sliderEl.style.setProperty('--energy-ratio', (stopPos / Math.max(1, spec.stops.length - 1)).toFixed(4));
        sliderEl.setAttribute('aria-valuenow', String(Math.round(stopPos)));
      }
      if (tipEl) tipEl.textContent = tooltipText;
      if (syncInput && inpEl) {
        inpEl.value = String(val);
        inpEl.style.width = `${Math.max(1.8, String(val).length + 0.5)}ch`;
      }
      onDraftMutate?.();
    };

    bindSteppedEnergySlider(sliderEl, {
      count: spec.stops.length,
      onStep: (stepIdx) => {
        syncSteppedVisual(spec.stops[stepIdx], true);
      }
    });

    inpEl?.addEventListener('input', () => {
      inpEl.style.width = `${Math.max(1.8, (inpEl.value || '0').length + 0.5)}ch`;
      const raw = inpEl.value.trim();
      if (/^\d+$/.test(raw)) {
        syncSteppedVisual(parseInt(raw, 10), false);
      }
    });

    inpEl?.addEventListener('change', () => {
      const raw = inpEl.value.trim();
      const parsed = /^\d+$/.test(raw) ? parseInt(raw, 10) : 0;
      syncSteppedVisual(parsed, true);
    });
  });

  host.querySelectorAll('[data-nic-toggle]').forEach((sw) => {
    sw.addEventListener('click', () => {
      if (sw.classList.contains('disabled')) return;
      const [idxStr, key] = (sw.getAttribute('data-nic-toggle') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !key) return;
      if (target.isLegacy && key === 'sriovEnabled') {
        return;
      }
      target[key] = !target[key];
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-mirror-mode]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const [idxStr, mode] = (btn.getAttribute('data-nic-mirror-mode') || '').split(':');
      const target = adapters[Number(idxStr)];
      if (!target || !mode) return;
      target.monitorMode = mode;
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-apply]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-nic-apply'));
      const target = adapters[idx];
      if (!validateNicPolicyConfig(target, state, vm, showNotice, rerender)) return;
      showNotice(`已应用“${target?.name || '网络适配器'}”端口策略`);
      renderDashboardSummary?.();
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-revert]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-nic-revert'));
      const target = adapters[idx];
      if (!target) return;
      target.vlanMode = 'Off';
      target.bandwidthLimitMbps = 0;
      target.stormLimit = 0;
      target.macSpoofing = false;
      target.dhcpGuard = false;
      target.routerGuard = false;
      target.teamingAllowed = false;
      target.monitorMode = 'None';
      target.sriovEnabled = false;
      showNotice('已恢复当前网卡默认端口策略');
      rerender();
    });
  });

  host.querySelectorAll('[data-nic-remove]').forEach((btn) => {
    btn.addEventListener('click', async () => {
      const idx = Number(btn.getAttribute('data-nic-remove'));
      const target = adapters[idx];
      if (!target) return;
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          btn.disabled = true;
          const prevAdaptersRef = vm.adapters;
          await ctx.serverAdapter.removeNetworkAdapter(vm.id, target);
          if (vm.adapters === prevAdaptersRef) await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice(`已移除“${target.name || '网络适配器'}”`);
        } catch (err) {
          btn.disabled = false;
          showNotice(err?.message || '移除网络适配器失败', 'error');
        }
        return;
      }
      const removed = adapters.splice(idx, 1)[0];
      if (adapters.length === 0) state.nicScenario = 'empty';
      else if (adapters.length === 1) state.nicScenario = 'single';
      renderDashboardSummary?.();
      rerender();
      showNotice(`已移除“${removed?.name || '网络适配器'}”`);
    });
  });

  // Open Guided Add Sub-view when clicking [+ 添加网卡]
  host.querySelector?.('#nicAddAdapterBtn')?.addEventListener('click', () => {
    const nextNum = adapters.length + 1;
    const hexTail = (10 + nextNum).toString(16).toUpperCase().padStart(2, '0');
    const activeSwitches = getActiveHostSwitches(state);
    state.nicAddForm = {
      isLegacy: false,
      targetSwitch: activeSwitches.length > 0 ? activeSwitches[0].name : '__disconnected__',
      isStaticMac: false,
      staticMac: ''
    };
    state.nicMode = 'add';
    rerender();
  });

  // Guided Add Sub-view Controls
  host.querySelector?.('#nicAddLegacySwitch')?.addEventListener('click', () => {
    const vmGen = getVmGeneration(state, vm);
    if (vmGen === 2 || vm?.running) return;
    state.nicAddForm.isLegacy = !state.nicAddForm.isLegacy;
    rerender();
  });

  host.querySelector?.('#nicAddSwitchSelect')?.addEventListener('change', (e) => {
    state.nicAddForm.targetSwitch = e.target.value || '__disconnected__';
    rerender();
  });

  host.querySelector?.('#nicAddStaticMacSwitch')?.addEventListener('click', () => {
    if (vm?.running) return;
    state.nicAddForm.isStaticMac = !state.nicAddForm.isStaticMac;
    rerender();
  });

  host.querySelector?.('#nicAddMacInput')?.addEventListener('input', (e) => {
    state.nicAddForm.staticMac = e.target.value;
  });

  if (typeof document !== 'undefined') {
    document.getElementById('nicAddCancelBtn')?.addEventListener('click', () => {
      state.nicMode = 'list';
      rerender();
    });

    document.getElementById('nicAddConfirmBtn')?.addEventListener('click', async () => {
    const form = state.nicAddForm || {};
    const nextNum = adapters.length + 1;
    const hexTail = (10 + nextNum).toString(16).toUpperCase().padStart(2, '0');
    const activeSwitches = getActiveHostSwitches(state);
    const isConnected = activeSwitches.length > 0 && form.targetSwitch !== '__disconnected__';
    const switchName = isConnected ? form.targetSwitch || activeSwitches[0].name : '';
    const useStaticMac = !vm.running && Boolean(form.isStaticMac);
    const macAddr = useStaticMac ? formatNicMac(form.staticMac) : `00:15:5D:01:2A:${hexTail}`;
    const isLegacy = getVmGeneration(state, vm) === 1 && !vm.running && Boolean(form.isLegacy);
    if (ctx.isLive && ctx.serverAdapter) {
      const addBtn = document.getElementById('nicAddConfirmBtn');
      if (addBtn) addBtn.disabled = true;
      try {
        const targetSw = isConnected ? activeSwitches.find((s) => s.name === switchName) : null;
        const prevAdaptersRef = vm.adapters;
        await ctx.serverAdapter.addNetworkAdapter(vm.id, {
          switchId: targetSw?.id || null,
          isConnected: Boolean(isConnected && targetSw?.id),
          staticMacAddress: useStaticMac ? macAddr : null,
          isLegacy
        });
        state.nicMode = 'list';
        if (vm.adapters === prevAdaptersRef) await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice('已添加网络适配器');
      } catch (err) {
        if (addBtn) addBtn.disabled = false;
        showNotice(err?.message || '添加网络适配器失败', 'error');
      }
      return;
    }
    const baseName = '网络适配器';

    adapters.forEach((a) => {
      a.expanded = false;
    });

    const created = {
      id: `nic-${Date.now()}`,
      name: nextNum === 1 ? baseName : `${baseName} ${nextNum}`,
      isLegacy,
      isConnected,
      switchName: switchName || 'Default Switch',
      macAddress: macAddr,
      isStaticMac: useStaticMac,
      ipv4: isConnected ? [switchName.includes('External') ? `192.168.1.${127 + nextNum}` : `172.24.118.${93 + nextNum}`] : [],
      ipv6: isConnected ? [`fe80::215:5dff:fe01:2a${hexTail.toLowerCase()}`] : [],
      vlanMode: 'Off',
      accessVlanId: 20,
      nativeVlanId: 1,
      trunkAllowedVlans: '10, 20, 30-40',
      pvlanMode: 'Isolated',
      pvlanPrimaryId: 100,
      pvlanSecondaryId: 101,
      bandwidthLimitMbps: 0,
      stormLimit: 0,
      macSpoofing: false,
      dhcpGuard: false,
      routerGuard: false,
      teamingAllowed: false,
      monitorMode: 'None',
      vmqEnabled: !isLegacy,
      sriovEnabled: false,
      ipsecOffloadEnabled: !isLegacy,
      expanded: true,
      activeSubTab: 'connection',
      advDrawerOpen: false
    };

    adapters.push(created);
    state.nicScenario = adapters.length > 1 ? 'multi' : 'single';
    state.nicEditTargetId = created.id;
    state.nicMode = 'list';
    renderDashboardSummary?.();
    rerender();
      showNotice(
        isConnected
          ? `已添加“${created.name}”并连接到 ${created.switchName}`
          : `已添加“${created.name}”（未连接虚拟网线）`
      );
    });
  }
}

/* ============================================================================
 * Serial Port Workbench (Aligned 1:1 with GPU / Storage / Network Cards)
 * ============================================================================ */

function normalizeSerialPipePath(raw) {
  const trimmed = String(raw || '').trim();
  if (!trimmed) return '';
  if (trimmed.startsWith('\\\\')) return trimmed;
  return `\\\\.\\pipe\\${trimmed.replace(/^\\+/, '')}`;
}

function getSerialPipePathError(pipePath) {
  const normalized = normalizeSerialPipePath(pipePath);
  if (!normalized) return null;
  if (!normalized.startsWith('\\\\')) {
    return '命名管道路径必须以 \\\\.\\pipe\\ 或 \\\\服务器\\pipe\\ 开头。';
  }
  const pipeMarker = normalized.toLowerCase().indexOf('\\pipe\\', 2);
  if (pipeMarker <= 2 || pipeMarker + 6 >= normalized.length) {
    return '命名管道路径格式无效，示例：\\\\.\\pipe\\my-vm-com1。';
  }
  const server = normalized.slice(2, pipeMarker);
  if (!server.trim() || server.includes('\\') || server.includes('/') || /\s/.test(server)) {
    return '命名管道服务器名格式无效，本地请使用 \\\\.\\pipe\\名称。';
  }
  const pipeName = normalized.slice(pipeMarker + 6);
  if (
    !pipeName.trim() ||
    pipeName === '.' ||
    pipeName === '..' ||
    pipeName.startsWith('\\') ||
    pipeName.endsWith('\\') ||
    pipeName.includes('\\\\') ||
    /[\x00-\x1f:/\*?"<>|]/.test(pipeName)
  ) {
    return '命名管道名称包含无效字符或格式有误，示例：\\\\.\\pipe\\my-vm-com1。';
  }
  return null;
}

function buildDefaultSerialPipePath(vm, port) {
  const seg =
    String(vm?.name || 'vm')
      .trim()
      .replace(/[^A-Za-z0-9._-]+/g, '-')
      .replace(/^-+|-+$/g, '') || 'vm';
  return `\\\\.\\pipe\\${seg}-com${port.portNumber}`;
}

function ensureSerialPortsForVm(state, vm, initialPorts) {
  if (!state.serialPortsByVm) state.serialPortsByVm = {};
  if (!state.serialPortsByVm[vm.id]) {
    state.serialPortsByVm[vm.id] = (initialPorts || []).map((p) => structuredClone(p));
  }
  return state.serialPortsByVm[vm.id];
}

export function renderSerialWorkbench(host, ctx) {
  const {
    state,
    vm,
    INITIAL_SERIAL_PORTS = [],
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml,
    showNotice,
    onLayoutNeeded,
    bindHostControls,
    setPageTabsTrailingAction
  } = ctx;

  setPageTabsTrailingAction?.('', null);

  const rerender = () => {
    renderSerialWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  const canModify = !vm?.running;
  const ports = ctx.isLive
    ? (state.serialPortsByVm[vm.id] = (INITIAL_SERIAL_PORTS || []).map((p) => structuredClone(p)))
    : ensureSerialPortsForVm(state, vm, INITIAL_SERIAL_PORTS);
  if (state.serialEditVmId !== vm.id) {
    state.serialMode = 'list';
    state.serialDraft = null;
  }

  const lockBannerHtml = '';

  // =========================================================================
  // View 2: 单独的串口设置子页（精简两项：命名管道路径 + 内核调试模式）
  // =========================================================================
  if (state.serialMode === 'config') {
    const targetIdx = ports.findIndex((p) => p.portNumber === state.serialEditPortNumber);
    const portIdx = targetIdx >= 0 ? targetIdx : 0;
    const port = ports[portIdx];
    if (!port) {
      state.serialMode = 'list';
      rerender();
      return;
    }

    if (!state.serialDraft || state.serialDraft.portNumber !== port.portNumber) {
      state.serialDraft = {
        portNumber: port.portNumber,
        pipePath: String(port.pipePath || '').trim(),
        debuggerMode: Boolean(port.debuggerMode)
      };
    }

    const draft = state.serialDraft;
    const draftTrimmed = String(draft.pipePath || '').trim();
    const hasDraftPipe = Boolean(draftTrimmed);
    const normalizedDraft = normalizeSerialPipePath(draftTrimmed);
    const dbgSupported = port.debuggerModeAvailable !== false;
    const debugEditable = canModify && dbgSupported && (hasDraftPipe || Boolean(normalizedDraft) || Boolean(draft.debuggerMode));
    const isSerialDirty = () => {
      const curRaw = String(draft.pipePath || '').trim();
      const origRaw = String(port.pipePath || '').trim();
      const curNorm = curRaw ? normalizeSerialPipePath(curRaw) : '';
      const origNorm = origRaw ? normalizeSerialPipePath(origRaw) : '';
      return curNorm !== origNorm || curRaw !== origRaw || Boolean(draft.debuggerMode) !== Boolean(port.debuggerMode);
    };
    const applyEnabled = canModify && isSerialDirty();

    setPageTabsTrailingAction?.(
      `<button class="winui-btn" id="serialSubviewBackBtn" type="button">返回</button><button class="winui-btn accent" id="serialSubApplyBtn" type="button" ${applyEnabled ? '' : 'disabled'}>应用</button>`,
      null
    );

    host.innerHTML = `
      <div class="dev-stack">
        <div class="isa-grid-2x2">
          <div class="isa-card uniform-1row span-2 ${canModify ? '' : 'is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(
                '命名管道路径',
                '输入短名称会自动补全为 \\\\.\\pipe\\名称，供 PuTTY / WinDbg 连接，留空后应用可断开连接。',
                canModify ? '' : '需要先关闭虚拟机'
              )}
              <input
                type="text"
                class="winui-textbox"
                id="serialSubPipeInput"
                style="width:260px;font-family:Consolas,monospace;font-size:13px;"
                value="${escapeDeviceHtml(draft.pipePath)}"
                placeholder="管道名或 \\\\.\\pipe\\名称"
                ${canModify ? '' : 'disabled'}
              />
            </div>
          </div>

          <div class="isa-card uniform-1row span-2 ${debugEditable ? '' : 'is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(
                '内核调试模式',
                '为 Windows 内核调试器（WinDbg）优化传输，普通串口控制台无需开启',
                !canModify ? '需要先关闭虚拟机' : !dbgSupported ? '当前虚拟机或版本不支持内核调试模式' : (debugEditable ? '' : '需先配置命名管道后才可开启内核调试模式'),
                !dbgSupported ? 'hard' : 'action'
              )}
              <div
                class="winui-switch ${draft.debuggerMode ? 'on' : ''} ${debugEditable ? '' : 'disabled'}"
                id="serialSubDebugSwitch"
                data-custom-switch="true"
                role="switch"
                aria-checked="${Boolean(draft.debuggerMode)}"
                title="${
                  !canModify
                    ? '关闭虚拟机后可修改'
                    : !dbgSupported
                      ? '当前虚拟机或版本不支持内核调试模式'
                      : debugEditable
                        ? '切换内核调试模式'
                        : '需先配置命名管道后才可开启内核调试模式'
                }"
              >
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
          </div>
        </div>

        ${lockBannerHtml}
      </div>
    `;

    const syncSubDebugAvailability = () => {
      const applyBtn = document.getElementById('serialSubApplyBtn') || host.querySelector('#serialSubApplyBtn');
      if (applyBtn) applyBtn.disabled = !(canModify && isSerialDirty());
      const dbgSw = host.querySelector('#serialSubDebugSwitch');
      if (!dbgSw) return;
      const norm = normalizeSerialPipePath(draft.pipePath);
      const canDbg = canModify && dbgSupported && (Boolean(norm) || Boolean(draft.debuggerMode));
      dbgSw.classList.toggle('disabled', !canDbg);
      dbgSw.closest('.isa-card')?.classList.toggle('is-disabled', !canDbg);
      const reason = !canModify ? '需要先关闭虚拟机' : !dbgSupported ? '当前虚拟机或版本不支持内核调试模式' : canDbg ? '' : '需先配置命名管道后才可开启内核调试模式';
      const dbgInfoBtn = dbgSw.closest('.isa-card-row')?.querySelector('.setting-info-btn');
      if (dbgInfoBtn) {
        const baseDesc = dbgInfoBtn.getAttribute('data-info-desc') || '';
        if (reason) {
          dbgInfoBtn.setAttribute('data-info-reason', reason);
          dbgInfoBtn.setAttribute('data-info-tone', !dbgSupported ? 'hard' : 'action');
        } else {
          dbgInfoBtn.removeAttribute('data-info-reason');
          dbgInfoBtn.removeAttribute('data-info-tone');
        }
        dbgInfoBtn.setAttribute('title', [baseDesc, reason].filter(Boolean).join('\n\n'));
      }
      dbgSw.setAttribute(
        'title',
        !canModify ? '关闭虚拟机后可修改' : !dbgSupported ? '当前虚拟机或版本不支持内核调试模式' : canDbg ? '切换内核调试模式' : '需先配置命名管道后才可开启内核调试模式'
      );
    };

    (document.getElementById('serialSubviewBackBtn') || host.querySelector('#serialSubviewBackBtn'))?.addEventListener('click', () => {
      state.serialMode = 'list';
      state.serialDraft = null;
      rerender();
    });

    host.querySelector('#serialSubPipeInput')?.addEventListener('input', (e) => {
      draft.pipePath = e.target.value;
      syncSubDebugAvailability();
    });

    host.querySelector('#serialSubDebugSwitch')?.addEventListener('click', () => {
      if (!canModify || !dbgSupported) return;
      const canDbg = Boolean(normalizeSerialPipePath(draft.pipePath)) || Boolean(draft.debuggerMode);
      if (!canDbg) return;
      draft.debuggerMode = !draft.debuggerMode;
      rerender();
    });

    const applyAndClose = async () => {
      if (!canModify || !isSerialDirty()) return;
      const raw = String(draft.pipePath || '').trim();
      if (raw) {
        const err = getSerialPipePathError(raw);
        if (err) {
          showNotice?.(err, 'error');
          return;
        }
      }
      const normalizedPipe = raw ? normalizeSerialPipePath(raw) : '';
      const nextDbg = Boolean(draft.debuggerMode);
      if (ctx.isLive && ctx.serverAdapter) {
        const applyBtn = document.getElementById('serialSubApplyBtn') || host.querySelector('#serialSubApplyBtn');
        if (applyBtn) applyBtn.disabled = true;
        try {
          await ctx.serverAdapter.saveSerialPort(vm.id, port.portNumber, normalizedPipe, nextDbg);
          port.pipePath = normalizedPipe;
          port.debuggerMode = nextDbg;
          state.serialMode = 'list';
          state.serialDraft = null;
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.(`已应用 ${port.name} 串口设置`);
        } catch (err) {
          if (applyBtn) applyBtn.disabled = false;
          showNotice?.(err?.message || `保存 ${port.name} 串口设置失败`, 'error');
        }
        return;
      }
      port.pipePath = normalizedPipe;
      port.debuggerMode = nextDbg;
      state.serialMode = 'list';
      state.serialDraft = null;
      rerender();
      showNotice?.(`已应用 ${port.name} 串口设置`);
    };

    host.querySelector('#serialSubPipeInput')?.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') {
        e.preventDefault();
        applyAndClose();
      }
    });

    (document.getElementById('serialSubApplyBtn') || host.querySelector('#serialSubApplyBtn'))?.addEventListener('click', applyAndClose);

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: 串口列表主视图（默认全部展开、无右侧箭头、齿轮进设置页、关闭直接清空）
  // =========================================================================
  const cardsHtml = ports
    .map((port, idx) => {
      const pipe = String(port.pipePath || '').trim();
      const isEnabled = Boolean(pipe);

      const badges = [];
      if (port.debuggerMode) badges.push('内核调试');
      const badgesHtml = badges.map((b) => `<span class="nic-head-badge">${escapeDeviceHtml(b)}</span>`).join('');

      const pipeDisplayText = isEnabled ? pipe : '未配置';

      return `
        <div class="dev-b-card is-expanded">
          <div class="dev-b-head is-static">
            <div class="tc-head-icon-box ${isEnabled ? '' : 'is-dimmed'}" style="width:38px;height:38px;font-size:17px;">
              <span class="fi fi-fluent">&#xF6A3;</span>
            </div>
            <div class="dev-b-identity">
              <div style="display:flex;align-items:center;gap:8px;min-width:0;flex-wrap:wrap;">
                <span class="dev-b-title">${escapeDeviceHtml(port.name)}</span>
                ${badgesHtml}
              </div>
            </div>
            <div class="dev-b-actions">
              <button
                class="round-icon-btn"
                title="配置串口设置"
                data-serial-open-config="${idx}"
                type="button"
              >
                <span class="fi" style="font-size:15px;">&#xE713;</span>
              </button>
              <div
                class="winui-switch ${isEnabled ? 'on' : ''} ${canModify ? '' : 'disabled'}"
                data-serial-enable="${idx}"
                data-custom-switch="true"
                role="switch"
                aria-checked="${isEnabled}"
                title="${canModify ? (isEnabled ? '关闭并清空命名管道' : '开启默认命名管道连接') : '关闭虚拟机后可修改'}"
              >
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
          </div>
          <div class="dev-b-body">
            <div class="dt-kv-grid is-title-first is-2col">
              ${renderTitleFirstKvItemHtml({
                title: '命名管道路径',
                stateText: escapeDeviceHtml(pipeDisplayText),
                copyVal: isEnabled ? escapeDeviceHtml(pipe) : '',
                wide: true
              })}
            </div>
          </div>
        </div>
      `;
    })
    .join('');

  host.innerHTML = `
    <div class="dev-stack">
      ${
        ports.length === 0
          ? `<div class="host-exp-muted" style="padding:12px 4px;">未检测到虚拟串口设备</div>`
          : `<div style="display:flex;flex-direction:column;gap:10px;">${cardsHtml}</div>`
      }
      ${lockBannerHtml}
    </div>
  `;

  host.querySelectorAll('[data-serial-open-config]').forEach((btn) => {
    btn.addEventListener('click', () => {
      const idx = Number(btn.getAttribute('data-serial-open-config'));
      const port = ports[idx];
      if (!port) return;
      state.serialEditVmId = vm.id;
      state.serialEditPortNumber = port.portNumber;
      state.serialDraft = null;
      state.serialMode = 'config';
      rerender();
    });
  });

  host.querySelectorAll('[data-serial-enable]').forEach((sw) => {
    sw.addEventListener('click', async () => {
      if (!canModify) return;
      const idx = Number(sw.getAttribute('data-serial-enable'));
      const port = ports[idx];
      if (!port) return;
      const wasEnabled = Boolean(port.pipePath && port.pipePath.trim());
      const nextPipe = wasEnabled ? '' : buildDefaultSerialPipePath(vm, port);
      const nextDbg = wasEnabled ? false : Boolean(port.debuggerMode);
      if (ctx.isLive && ctx.serverAdapter) {
        try {
          await ctx.serverAdapter.saveSerialPort(vm.id, port.portNumber, nextPipe, nextDbg);
          port.pipePath = nextPipe;
          port.debuggerMode = nextDbg;
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.(wasEnabled ? `已关闭 ${port.name} 命名管道连接` : `已开启 ${port.name} 命名管道连接`);
        } catch (err) {
          showNotice?.(err?.message || `修改 ${port.name} 串口开关失败`, 'error');
        }
        return;
      }
      port.pipePath = nextPipe;
      rerender();
      showNotice?.(wasEnabled ? `已关闭 ${port.name} 命名管道连接` : `已开启 ${port.name} 命名管道连接`);
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}

/* ============================================================================
 * vTPM Workbench (Restrained View 1 Card + Full Hidden WMI View 2 Settings)
 * ============================================================================ */

function ensureVtpmForVm(state, vm, initialByVm) {
  if (!state.vtpmByVm) state.vtpmByVm = {};
  if (!state.vtpmByVm[vm.id]) {
    const seed = initialByVm?.[vm.id];
    state.vtpmByVm[vm.id] = seed
      ? structuredClone(seed)
      : {
          kpConfigured: false,
          hasPreviousKey: false,
          boundHost: '',
          authorizedHosts: [],
          signingThumbprint: '',
          guestStateFile: `C:\\ProgramData\\Microsoft\\Windows\\Hyper-V\\${vm?.name || 'VM'}\\Virtual Machines\\${String(vm.id || 'vm').toUpperCase()}.vmgs`
        };
  }
  const vtpm = state.vtpmByVm[vm.id];
  if (!Array.isArray(vtpm.authorizedHosts)) {
    vtpm.authorizedHosts = vtpm.kpConfigured
      ? [
          {
            id: 'local',
            name: 'Saniye',
            thumbprint: vtpm.signingThumbprint || '839EAFC9E638F592D603684F60CC3514A2288CF5',
            isLocal: true
          }
        ]
      : [];
  }
  if (vtpm.hasPreviousKey == null) vtpm.hasPreviousKey = Boolean(vtpm.kpConfigured);
  return vtpm;
}

function snapshotVtpmKey(vtpm) {
  vtpm._prevKeySnapshot = {
    kpConfigured: Boolean(vtpm.kpConfigured),
    boundHost: String(vtpm.boundHost || ''),
    authorizedHosts: structuredClone(vtpm.authorizedHosts || []),
    signingThumbprint: String(vtpm.signingThumbprint || '')
  };
  vtpm.hasPreviousKey = true;
}

function bindVtpmToCurrentHost(vtpm, vm) {
  if (vtpm.kpConfigured) snapshotVtpmKey(vtpm);
  const vmIdRaw = String(vm?.id || 'vm').replace(/[^a-f0-9]/gi, '').toUpperCase().padEnd(12, 'A');
  const rev = (vtpm._revCount = (vtpm._revCount || 0) + 1);
  const hexTag = `${(0xA0 + (rev % 80)).toString(16).toUpperCase()}${vmIdRaw.slice(0, 6)}`;
  const thumb = `${hexTag}E9638F592D603684F60CC3514A2288CF5`.slice(0, 40);
  vtpm.kpConfigured = true;
  vtpm.hasPreviousKey = true;
  vtpm.boundHost = '当前宿主机 (Saniye)';
  vtpm.signingThumbprint = thumb;
  vtpm.authorizedHosts = [
    {
      id: 'local',
      name: 'Saniye',
      thumbprint: thumb,
      isLocal: true
    }
  ];
  if (!vtpm.guestStateFile) {
    vtpm.guestStateFile = `C:\\ProgramData\\Microsoft\\Windows\\Hyper-V\\${vm?.name || 'VM'}\\Virtual Machines\\${String(vm.id || 'vm').toUpperCase()}.vmgs`;
  }
}

export function ensureVtpmHostKeyForVm(state, vm, initialByVm) {
  const vtpm = ensureVtpmForVm(state, vm, initialByVm);
  if (!vtpm.kpConfigured) {
    bindVtpmToCurrentHost(vtpm, vm);
  }
  return vtpm;
}

function restoreVtpmPreviousKey(vtpm) {
  if (!vtpm.hasPreviousKey) return false;
  const current = {
    kpConfigured: Boolean(vtpm.kpConfigured),
    boundHost: String(vtpm.boundHost || ''),
    authorizedHosts: structuredClone(vtpm.authorizedHosts || []),
    signingThumbprint: String(vtpm.signingThumbprint || '')
  };
  if (vtpm._prevKeySnapshot) {
    Object.assign(vtpm, structuredClone(vtpm._prevKeySnapshot));
    vtpm._prevKeySnapshot = current;
  } else {
    vtpm._prevKeySnapshot = current;
    const prevThumb = `74C8F1A0${String(vtpm.signingThumbprint || '92D603684F60CC3514A2288CF5').slice(8)}`.slice(0, 40);
    vtpm.signingThumbprint = prevThumb;
    if (Array.isArray(vtpm.authorizedHosts) && vtpm.authorizedHosts[0]) {
      vtpm.authorizedHosts[0].thumbprint = prevThumb;
    }
  }
  vtpm.hasPreviousKey = true;
  return true;
}

function parseGuardianHostName(certPath) {
  const base = String(certPath || '')
    .trim()
    .split(/[\\/]/)
    .pop()
    ?.replace(/\.(xml|cer|crt|pfx|pem|der|hgs)$/i, '')
    .replace(/-?Guardian$/i, '')
    .trim();
  return base || '';
}

function buildThumbprintForSeed(seedText) {
  let acc = 0x5A3C91F2;
  for (let i = 0; i < seedText.length; i += 1) {
    acc = ((acc * 131) ^ seedText.charCodeAt(i)) >>> 0;
  }
  return `${acc.toString(16).toUpperCase().padStart(8, '0')}B7C50129A88F3C10E4B792D18C650412`.slice(0, 40);
}

function buildVtpmGuardianCertXml(vtpm) {
  const hostName = 'Saniye';
  const thumb = String(vtpm?.signingThumbprint || buildThumbprintForSeed(hostName));
  return [
    '<?xml version="1.0" encoding="utf-8"?>',
    `<Guardian Name="${escapeDeviceHtml(hostName)}" SigningThumbprint="${escapeDeviceHtml(thumb)}" ExportedAt="${new Date().toISOString()}" />`,
    ''
  ].join('\n');
}

function parseGuardianCertPayload(input) {
  if (input && typeof input === 'object') {
    const fileName = String(input.fileName || input.name || '');
    const content = String(input.content || '');
    const attrNameMatch = content.match(/\b(?:HostName|Name)\s*=\s*["']([^"']+)["']/i);
    const elemNameMatch = content.match(/<(?:HostName|Name)\b[^>]*>([^<]+)<\/(?:HostName|Name)>/i);
    const thumbMatch = content.match(/\b(?:SigningThumbprint|Thumbprint)\s*=\s*["']([A-Fa-f0-9]{16,64})["']/i);
    const hostName = (attrNameMatch?.[1] || elemNameMatch?.[1] || '').trim() || parseGuardianHostName(fileName);
    return { hostName, thumbprint: thumbMatch?.[1]?.toUpperCase() || '' };
  }
  return { hostName: parseGuardianHostName(input), thumbprint: '' };
}

function getSameOriginPickerWindow() {
  if (typeof window === 'undefined') return null;
  try {
    if (window.top && window.top.location?.origin === window.location?.origin) {
      return window.top;
    }
  } catch {
    // Ignore cross-origin frame access errors and use current window
  }
  return window;
}

async function saveVtpmGuardianCertFile(suggestedName, content) {
  const pickerWin = getSameOriginPickerWindow();
  if (pickerWin && typeof pickerWin.showSaveFilePicker === 'function') {
    try {
      const handle = await pickerWin.showSaveFilePicker({
        suggestedName,
        types: [
          {
            description: '宿主机证书文件',
            accept: {
              'text/xml': ['.xml'],
              'application/x-x509-ca-cert': ['.cer', '.crt']
            }
          }
        ]
      });
      const writable = await handle.createWritable();
      await writable.write(content);
      await writable.close();
      return { ok: true, fileName: handle.name || suggestedName };
    } catch (err) {
      if (err?.name === 'AbortError') return { ok: false, cancelled: true };
    }
  }
  if (typeof document !== 'undefined' && typeof URL !== 'undefined' && typeof URL.createObjectURL === 'function' && typeof Blob !== 'undefined') {
    const blob = new Blob([content], { type: 'application/xml;charset=utf-8' });
    const url = URL.createObjectURL(blob);
    const link = document.createElement('a');
    link.href = url;
    link.download = suggestedName;
    link.style.display = 'none';
    document.body?.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1000);
    return { ok: true, fileName: suggestedName };
  }
  return { ok: true, fileName: suggestedName };
}

function pickCertViaInputElement() {
  if (typeof document === 'undefined' || typeof document.createElement !== 'function') {
    return Promise.resolve(null);
  }
  return new Promise((resolve) => {
    const input = document.createElement('input');
    input.type = 'file';
    input.accept = '.xml,.cer,.crt,.pfx,.pem,.der,.hgs';
    input.style.display = 'none';
    let settled = false;
    const finish = (val) => {
      if (settled) return;
      settled = true;
      input.remove();
      resolve(val);
    };
    input.addEventListener('change', async () => {
      const file = input.files?.[0];
      if (!file) {
        finish(null);
        return;
      }
      const content = typeof file.text === 'function' ? await file.text().catch(() => '') : '';
      finish({ fileName: file.name, content });
    });
    input.addEventListener('cancel', () => finish(null));
    document.body?.appendChild(input);
    input.click();
  });
}

async function openVtpmGuardianCertFile() {
  const pickerWin = getSameOriginPickerWindow();
  if (pickerWin && typeof pickerWin.showOpenFilePicker === 'function') {
    try {
      const [handle] = await pickerWin.showOpenFilePicker({
        multiple: false,
        types: [
          {
            description: '宿主机证书文件',
            accept: {
              'text/xml': ['.xml'],
              'application/x-x509-ca-cert': ['.cer', '.crt'],
              'application/x-pkcs12': ['.pfx']
            }
          }
        ]
      });
      if (!handle) return null;
      const file = await handle.getFile();
      const content = typeof file.text === 'function' ? await file.text().catch(() => '') : '';
      return { fileName: file.name || handle.name, content };
    } catch (err) {
      if (err?.name === 'AbortError') return null;
    }
  }
  return pickCertViaInputElement();
}

function grantHostCertificateToVtpm(vtpm, certInput) {
  if (!vtpm.kpConfigured) return { ok: false, reason: '请先启用 vTPM 或签发当前宿主机密钥' };
  const { hostName, thumbprint } = parseGuardianCertPayload(certInput);
  if (!hostName) return { ok: false, reason: '请选择有效的证书文件' };
  const exists = (vtpm.authorizedHosts || []).some(
    (item) => item.name.toLowerCase() === hostName.toLowerCase() || (item.isLocal && hostName.toLowerCase() === 'saniye')
  );
  if (exists) return { ok: false, reason: `“${hostName}”宿主机的证书已在授权列表中` };
  snapshotVtpmKey(vtpm);
  vtpm.authorizedHosts.push({
    id: `host-${hostName.toLowerCase().replace(/[^a-z0-9\u4e00-\u9fa5_-]/g, '-')}-${vtpm.authorizedHosts.length + 1}`,
    name: hostName,
    thumbprint: thumbprint || buildThumbprintForSeed(hostName),
    isLocal: false
  });
  return { ok: true, hostName };
}

function revokeHostFromVtpm(vtpm, hostId) {
  const idx = (vtpm.authorizedHosts || []).findIndex((item) => item.id === hostId && !item.isLocal);
  if (idx < 0) return null;
  snapshotVtpmKey(vtpm);
  const [removed] = vtpm.authorizedHosts.splice(idx, 1);
  return removed;
}

function buildVtpmInfobarHtml({
  isGen1,
  isRunning,
  isShielded,
  kpMissing,
  isSettingsView = false,
  settingsTab = 'keys'
}) {
  if (isGen1) {
    if (isSettingsView && settingsTab === 'policy') {
      return renderStorageInlineBannerHtml({
        severity: 'info',
        text: '仅第 2 代虚拟机支持 vTPM 策略'
      });
    }
    return '';
  }
  if (kpMissing && !isSettingsView) {
    return renderStorageInlineBannerHtml({
      severity: 'warning',
      text: '当前宿主机无法解开此 vTPM，虚拟机可能从其他宿主机拷贝而来，需重新绑定后才可启动',
      actionHtml: '<button class="winui-btn st-pinspect-fix-btn" id="vtpmRebindHostBtn" type="button">重新绑定当前宿主机</button>'
    });
  }
  if (isShielded && (!isSettingsView || settingsTab === 'policy')) {
    return renderStorageInlineBannerHtml({
      severity: 'warning',
      text: isSettingsView
        ? '已启用受防护模式，安全策略已锁定，如需修改请先前往“高级 -> 安全”关闭受防护模式，密钥修复不受影响'
        : '已启用受防护模式，vTPM 已锁定开启，如需关闭请先前往“高级 -> 安全”关闭受防护模式'
    });
  }
  return '';
}

export function renderVtpmWorkbench(host, ctx) {
  const {
    state,
    vm,
    INITIAL_VTPM_BY_VM = {},
    renderTitleFirstKvItemHtml,
    renderSettingLabelHtml = (title) => `<span>${escapeDeviceHtml(title)}</span>`,
    showNotice,
    onLayoutNeeded,
    bindHostControls,
    setPageTabsTrailingAction
  } = ctx;

  setPageTabsTrailingAction?.('', null);

  if (state.vtpmLastVmId !== vm.id) {
    state.vtpmLastVmId = vm.id;
    state.vtpmConfirmDisable = false;
    state.vtpmMode = 'main';
    state.vtpmSettingsTab = 'keys';
  }
  if (state.vtpmMode !== 'settings') state.vtpmMode = 'main';
  if (state.vtpmSettingsTab !== 'policy') state.vtpmSettingsTab = 'keys';

  const vtpm = ctx.isLive && INITIAL_VTPM_BY_VM?.[vm.id]
    ? ((state.vtpmByVm ||= {})[vm.id] = structuredClone(INITIAL_VTPM_BY_VM[vm.id]))
    : ensureVtpmForVm(state, vm, INITIAL_VTPM_BY_VM);
  const isLiveVtpm = Boolean(ctx.isLive && ctx.serverAdapter);
  const adv = state.advSettings;
  const isGen1 = vm?.generation === 1 || vm?.gen === 1;
  const isRunning = Boolean(vm?.running);
  const isShielded = !isGen1 && Boolean(adv.shielding);
  const isTpmEnabled = !isGen1 && Boolean(adv.tpmEnabled);
  const isEncryptEnabled = !isGen1 && Boolean(adv.encryptState);
  const canToggleTpm = !isGen1 && !isRunning && !isShielded;
  const kpMissingWhenEnabled = isTpmEnabled && !vtpm.kpConfigured;
  const authorizedHosts = isGen1 ? [] : vtpm.authorizedHosts || [];

  const rerender = () => {
    renderVtpmWorkbench(host, withFreshVmContext(ctx, vm));
    bindHostControls?.(host);
    requestAnimationFrame(() => onLayoutNeeded?.());
  };

  // =========================================================================
  // View 2: vTPM 设置子页（密钥操作 + WMI 隐藏安全与迁移策略，与高级页无重复）
  // =========================================================================
  if (state.vtpmMode === 'settings') {
    const canModifyCommon = !isGen1 && !isRunning && !isShielded;
    const canModifyTpmPolicies = canModifyCommon && isTpmEnabled;
    const canResetKey = !isGen1 && !isRunning;
    const canRestoreKey = canResetKey && Boolean(vtpm.hasPreviousKey);
    const canExportCert = !isGen1;
    const canImportCert = canResetKey && Boolean(vtpm.kpConfigured);
    const lockReason = isGen1
      ? '仅第 2 代虚拟机支持'
      : isRunning
        ? '关闭虚拟机后可修改'
        : isShielded
          ? '已由受防护模式锁定'
          : '';

    const policySpecs = [
      {
        key: 'bindHostTpm',
        title: '绑定宿主机物理 TPM',
        desc: '将解锁密钥绑定到当前宿主机主板的物理 TPM 芯片，整机拷贝到其他宿主机将无法启动，更换主板后也无法解锁',
        checked: isTpmEnabled && Boolean(adv.bindHostTpm),
        enabled: canModifyTpmPolicies,
        disabledTip: lockReason || '需先开启 vTPM 后才可修改',
        reasonTone: isGen1 ? 'hard' : 'action',
        span2: false
      },
      {
        key: 'vbsOptOut',
        title: '禁用 VBS',
        desc: '关闭虚拟机内部的基于虚拟化的安全（VBS，如内核隔离与内存完整性），仅在兼容排障时开启',
        checked: !isGen1 && Boolean(adv.vbsOptOut),
        enabled: canModifyCommon,
        disabledTip: lockReason,
        reasonTone: isGen1 ? 'hard' : 'action',
        span2: false
      },
      {
        key: 'migratableDisabled',
        title: '禁止跨宿主机迁移',
        desc: '限制此虚拟机禁止在多台 Hyper-V 宿主机之间进行实时迁移或导出受保护状态',
        checked: !isGen1 && Boolean(adv.migratableDisabled),
        enabled: canModifyCommon,
        disabledTip: lockReason,
        reasonTone: isGen1 ? 'hard' : 'action',
        span2: true
      }
    ];

    const policyCardsHtml = policySpecs
      .map(
        (item) => `
          <div class="isa-card uniform-1row ${item.span2 ? 'span-2' : ''} ${item.enabled ? '' : 'is-disabled'}">
            <div class="isa-card-row">
              ${renderSettingLabelHtml(item.title, item.desc, item.enabled ? '' : item.disabledTip, item.reasonTone)}
              <div
                class="winui-switch ${item.checked ? 'on' : ''} ${item.enabled ? '' : 'disabled'}"
                data-vtpm-policy-key="${item.key}"
                data-custom-switch="true"
                role="switch"
                aria-checked="${Boolean(item.checked)}"
                aria-disabled="${!item.enabled}"
                title="${escapeDeviceHtml(item.enabled ? `切换${item.title}` : item.disabledTip)}"
              >
                <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
              </div>
            </div>
          </div>
        `
      )
      .join('');

    const authorizedListHtml =
      !isGen1 && authorizedHosts.length > 0
        ? `
          <div style="display:flex;flex-direction:column;gap:6px;margin-top:2px;">
            ${authorizedHosts
              .map(
                (entry) => `
                  <div style="display:flex;align-items:center;justify-content:space-between;gap:12px;padding:7px 10px;border-radius:6px;background:var(--SubtleFillColorTertiaryBrush);">
                    <div style="display:flex;align-items:center;gap:8px;min-width:0;">
                      <span style="font-size:12.5px;color:var(--TextFillColorPrimaryBrush);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${escapeDeviceHtml(entry.name)}</span>
                      <span class="nic-head-badge">${entry.isLocal ? '当前宿主机' : '已授权'}</span>
                    </div>
                    <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
                      <span style="font-family:Consolas,monospace;font-size:11.5px;color:var(--TextFillColorSecondaryBrush);">${escapeDeviceHtml(String(entry.thumbprint || '').slice(0, 12))}</span>
                      ${
                        entry.isLocal
                          ? ''
                          : `<button class="winui-btn vtpm-host-remove-btn" data-vtpm-revoke-host="${escapeDeviceHtml(entry.id)}" type="button" ${canImportCert ? '' : 'disabled'}>移除</button>`
                      }
                    </div>
                  </div>
                `
              )
              .join('')}
          </div>
        `
        : '';

    const settingsTab = state.vtpmSettingsTab === 'policy' ? 'policy' : 'keys';
    const lockBannerHtml = buildVtpmInfobarHtml({
      isGen1,
      isRunning,
      isShielded,
      kpMissing: false,
      isSettingsView: true,
      settingsTab
    });
    const settingsTabsHtml = renderPivotTrackHtml(
      `
        <button
          class="st-pivot-btn ${settingsTab === 'keys' ? 'active' : ''}"
          data-vtpm-settings-tab="keys"
          type="button"
          role="tab"
          aria-selected="${settingsTab === 'keys'}"
        >
          <span class="fi" style="font-size:15px;">&#xE72E;</span>
          <span>密钥</span>
        </button>
        <button
          class="st-pivot-btn ${settingsTab === 'policy' ? 'active' : ''}"
          data-vtpm-settings-tab="policy"
          type="button"
          role="tab"
          aria-selected="${settingsTab === 'policy'}"
        >
          <span class="fi" style="font-size:15px;">&#xE713;</span>
          <span>策略</span>
        </button>
      `,
      '<button class="winui-btn" id="vtpmSettingsBackBtn" type="button">返回</button>',
      { pivotActionStyle: state.pivotActionStyle, setPageTabsTrailingAction: ctx.setPageTabsTrailingAction }
    );

    const resetKeyReason = isGen1 ? '仅第 2 代虚拟机支持' : isRunning ? '关闭虚拟机后可修改' : '';
    const restoreKeyReason = resetKeyReason || (!vtpm.hasPreviousKey ? '暂无可还原的先前密钥' : '');
    const authCardDimmed = isGen1 || isRunning;
    const authCardReason = isGen1 ? '仅第 2 代虚拟机支持' : isRunning ? '关闭虚拟机后可修改授权列表' : !vtpm.kpConfigured ? '需先签发当前宿主机密钥' : '';

    const settingsBodyHtml =
      settingsTab === 'keys'
        ? `
          <div class="isa-grid-2x2">
            <div class="isa-card uniform-1row span-2 ${canResetKey ? '' : 'is-disabled'}">
              <div class="isa-card-row">
                ${renderSettingLabelHtml(
                  '重新签发',
                  '使用当前宿主机证书重新生成 vTPM 解锁密钥，适用于从其他宿主机迁移后无法开机时修复。若系统内启用了 BitLocker，下次开机需要输入恢复密钥',
                  canResetKey ? '' : resetKeyReason,
                  isGen1 ? 'hard' : 'action'
                )}
                <button class="winui-btn" id="vtpmResetLocalKeyBtn" type="button" ${canResetKey ? '' : 'disabled'}>签发</button>
              </div>
            </div>

            <div class="isa-card uniform-1row span-2 ${canRestoreKey ? '' : 'is-disabled'}">
              <div class="isa-card-row">
                ${renderSettingLabelHtml(
                  '撤销上次修改',
                  '恢复到上一次修改或重签之前还能正常启动的解锁密钥',
                  canRestoreKey ? '' : restoreKeyReason,
                  isGen1 ? 'hard' : 'action'
                )}
                <button class="winui-btn" id="vtpmRestoreKeyBtn" type="button" ${canRestoreKey ? '' : 'disabled'}>还原</button>
              </div>
            </div>

            <div class="isa-card uniform-1row span-2 ${authCardDimmed ? 'is-disabled' : ''}">
              <div class="isa-card-row">
                ${renderSettingLabelHtml(
                  '授权其他宿主机启动',
                  '导出当前宿主机证书供其他宿主机导入，或选择其他宿主机导出的证书文件以允许其直接启动此虚拟机',
                  authCardReason,
                  isGen1 ? 'hard' : 'action'
                )}
                <div style="display:flex;align-items:center;gap:8px;flex-shrink:0;">
                  <button class="winui-btn" id="vtpmExportCertBtn" type="button" ${canExportCert ? '' : 'disabled'}>导出宿主机证书</button>
                  <button class="winui-btn" id="vtpmImportCertBtn" type="button" ${canImportCert ? '' : 'disabled'}>添加授权</button>
                </div>
              </div>
              ${authorizedListHtml}
            </div>
          </div>
        `
        : `
          <div class="isa-grid-2x2">
            ${policyCardsHtml}
          </div>
        `;

    host.innerHTML = `
      <div class="dev-stack">
        ${settingsTabsHtml}
        ${settingsBodyHtml}
        ${lockBannerHtml}
      </div>
    `;

    host.querySelectorAll('[data-vtpm-settings-tab]').forEach((btn) => {
      btn.addEventListener('click', () => {
        const nextTab = btn.getAttribute('data-vtpm-settings-tab');
        if (!nextTab || nextTab === state.vtpmSettingsTab) return;
        state.vtpmSettingsTab = nextTab;
        rerender();
      });
    });

    host.querySelector('#vtpmResetLocalKeyBtn')?.addEventListener('click', async () => {
      if (!canResetKey) return;
      if (isLiveVtpm) {
        try {
          await ctx.serverAdapter.reissueVtpmKey(vm.id);
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.('已用当前宿主机重新签发解锁密钥');
        } catch (err) {
          showNotice?.(err?.message || '重新签发 vTPM 密钥失败', 'error');
        }
        return;
      }
      bindVtpmToCurrentHost(vtpm, vm);
      rerender();
      showNotice?.('已用当前宿主机重新签发解锁密钥');
    });

    host.querySelector('#vtpmRestoreKeyBtn')?.addEventListener('click', async () => {
      if (!canRestoreKey) return;
      if (isLiveVtpm) {
        try {
          await ctx.serverAdapter.restoreVtpmKey(vm.id);
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.('已恢复到上一次可用的解锁密钥');
        } catch (err) {
          showNotice?.(err?.message || '恢复先前密钥失败', 'error');
        }
        return;
      }
      if (restoreVtpmPreviousKey(vtpm)) {
        rerender();
        showNotice?.('已恢复到上一次可用的解锁密钥');
      }
    });

    host.querySelector('#vtpmExportCertBtn')?.addEventListener('click', async () => {
      if (!canExportCert) return;
      if (isLiveVtpm) {
        try {
          const exported = await ctx.serverAdapter.exportVtpmGuardianCert(vm.id);
          const suggestedName = exported?.fileName || 'Guardian.xml';
          const saver = typeof ctx.saveVtpmCertFile === 'function' ? ctx.saveVtpmCertFile : saveVtpmGuardianCertFile;
          const result = await saver(suggestedName, exported?.xmlContent || '');
          if (result && !result.cancelled && result.ok) {
            showNotice?.(`已导出当前宿主机证书：${result.fileName || suggestedName}`);
          }
        } catch (err) {
          showNotice?.(err?.message || '导出宿主机证书失败', 'error');
        }
        return;
      }
      const suggestedName = 'Saniye-Guardian.xml';
      const xmlText = buildVtpmGuardianCertXml(vtpm);
      const saver = typeof ctx.saveVtpmCertFile === 'function' ? ctx.saveVtpmCertFile : saveVtpmGuardianCertFile;
      const result = await saver(suggestedName, xmlText);
      if (!result || result.cancelled || !result.ok) return;
      showNotice?.(`已导出当前宿主机证书：${result.fileName || suggestedName}`);
    });

    host.querySelector('#vtpmImportCertBtn')?.addEventListener('click', async () => {
      if (!canImportCert) return;
      const picker = typeof ctx.pickVtpmCertFile === 'function' ? ctx.pickVtpmCertFile : openVtpmGuardianCertFile;
      const picked = await picker();
      if (!picked) return;
      if (isLiveVtpm) {
        try {
          const payload = picked.hostPath
            ? { hostPath: picked.hostPath }
            : { xmlContent: String(picked.xmlContent ?? picked.content ?? '') };
          await ctx.serverAdapter.grantVtpmHost(vm.id, payload);
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.('已授权该宿主机证书启动此虚拟机');
        } catch (err) {
          showNotice?.(err?.message || '授权宿主机证书失败', 'error');
        }
        return;
      }
      const res = grantHostCertificateToVtpm(vtpm, picked);
      if (!res.ok) {
        showNotice?.(res.reason, 'warning');
        return;
      }
      rerender();
      showNotice?.(`已授权“${res.hostName}”启动此虚拟机`);
    });

    host.querySelectorAll('[data-vtpm-revoke-host]').forEach((btn) => {
      btn.addEventListener('click', async () => {
        if (!canImportCert) return;
        const targetId = btn.getAttribute('data-vtpm-revoke-host');
        if (isLiveVtpm) {
          const entry = (vtpm.authorizedHosts || []).find((item) => item.id === targetId && !item.isLocal);
          if (!entry) return;
          try {
            await ctx.serverAdapter.revokeVtpmHost(
              vm.id,
              entry.signingThumbprint || entry.thumbprint || '',
              entry.encryptionThumbprint || entry.thumbprint || ''
            );
            await ctx.refreshVm?.(vm.id);
            rerender();
            showNotice?.(`已移除“${entry.name}”的启动授权`);
          } catch (err) {
            showNotice?.(err?.message || '撤销宿主机授权失败', 'error');
          }
          return;
        }
        const removed = revokeHostFromVtpm(vtpm, targetId);
        if (removed) {
          rerender();
          showNotice?.(`已移除“${removed.name}”的启动授权`);
        }
      });
    });

    host.querySelectorAll('[data-vtpm-policy-key]').forEach((sw) => {
      sw.addEventListener('click', async () => {
        const key = sw.getAttribute('data-vtpm-policy-key');
        const spec = policySpecs.find((p) => p.key === key);
        if (!spec || !spec.enabled) return;
        const nextVal = !adv[key];
        if (isLiveVtpm) {
          const policyMap = {
            bindHostTpm: 'BindToHostTpm',
            vbsOptOut: 'VirtualizationBasedSecurityOptOut',
            migratableDisabled: 'DisableMigration'
          };
          const policyEnum = policyMap[key];
          if (!policyEnum) return;
          try {
            await ctx.serverAdapter.setVtpmPolicy(vm.id, policyEnum, nextVal);
            adv[key] = nextVal;
            await ctx.refreshVm?.(vm.id);
            rerender();
            showNotice?.('已应用');
          } catch (err) {
            showNotice?.(err?.message || '应用 vTPM 策略失败', 'error');
          }
          return;
        }
        adv[key] = nextVal;
        rerender();
        showNotice?.('已应用');
      });
    });

    (document.getElementById('vtpmSettingsBackBtn') || host.querySelector('#vtpmSettingsBackBtn'))?.addEventListener('click', () => {
      state.vtpmMode = 'main';
      rerender();
    });

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: vTPM 主视图（精简状态卡 + 齿轮进设置页）
  // =========================================================================
  const subParts = [];
  if (isGen1) {
    subParts.push('第 1 代虚拟机不支持');
  } else if (isTpmEnabled && vtpm.kpConfigured) {
    if (authorizedHosts.length > 1) {
      subParts.push(`已授权 ${authorizedHosts.length} 个宿主机`);
    }
  } else if (kpMissingWhenEnabled) {
    subParts.push('缺少当前宿主机密钥');
  } else {
    subParts.push('未启用');
  }
  const subtitleHtml = subParts.length
    ? `<div class="dev-b-sub ${kpMissingWhenEnabled ? 'is-caution' : ''}">${subParts
        .map((part) => `<span class="dev-b-sub-part">${escapeDeviceHtml(part)}</span>`)
        .join('')}</div>`
    : '';

  const inlineDisableConfirmHtml =
    state.vtpmConfirmDisable && canToggleTpm && isTpmEnabled
      ? `
        <div class="dev-inline-danger-box" data-stop-prop>
          <div class="dev-inline-danger-info">
            <span class="winui-floating-banner-badge is-warning" style="margin-top:1px;flex-shrink:0;">${ST_PARENT_BADGE_GLYPHS.warning}</span>
            <div class="dev-inline-danger-text">
              <div class="dev-inline-danger-title">确认关闭 vTPM？</div>
              <div class="dev-inline-danger-path" style="white-space:normal;">${
                isEncryptEnabled
                  ? '关闭将同时关闭“状态与迁移加密”，且系统内 BitLocker 可能要求恢复密钥。'
                  : '关闭后系统内依赖 vTPM 的 BitLocker 或安全解锁功能将受影响。'
              }</div>
            </div>
          </div>
          <div class="dev-inline-danger-actions">
            <button class="winui-btn" id="vtpmDisableCancelBtn" type="button">取消</button>
            <button class="winui-btn danger" id="vtpmDisableConfirmBtn" type="button">确认关闭</button>
          </div>
        </div>
      `
      : '';

  const boundHostText = isGen1 ? '不支持' : vtpm.kpConfigured ? vtpm.boundHost || '当前宿主机' : '未绑定';
  const vmgsPath = !isGen1 && vtpm.guestStateFile ? vtpm.guestStateFile : '';
  const vmgsText = isGen1 ? '不适用' : vmgsPath || '未生成';

  const switchTooltip = isGen1
    ? '仅第 2 代虚拟机支持 vTPM'
    : isRunning
      ? '关闭虚拟机后可修改'
      : isShielded
        ? '已由受防护模式锁定开启'
        : isTpmEnabled
          ? '关闭 vTPM'
          : '启用 vTPM';

  host.innerHTML = `
    <div class="dev-stack">
      <div class="dev-b-card is-expanded">
        <div class="dev-b-head is-static">
          <div class="tc-head-icon-box ${isTpmEnabled ? '' : 'is-dimmed'}" style="width:38px;height:38px;font-size:17px;">
            <span class="fi fi-fluent">&#xEAD1;</span>
          </div>
          <div class="dev-b-identity">
            <div class="dev-b-title">vTPM</div>
            ${subtitleHtml}
          </div>
          <div class="dev-b-actions">
            <button
              class="round-icon-btn"
              id="vtpmOpenSettingsBtn"
              title="配置 vTPM 密钥与高级安全设置"
              type="button"
            >
              <span class="fi" style="font-size:15px;">&#xE713;</span>
            </button>
            <div
              class="winui-switch ${isTpmEnabled ? 'on' : ''} ${canToggleTpm ? '' : 'disabled'}"
              id="vtpmEnableSwitch"
              data-custom-switch="true"
              role="switch"
              aria-checked="${isTpmEnabled}"
              title="${escapeDeviceHtml(switchTooltip)}"
            >
              <div class="winui-switch-track"><div class="winui-switch-thumb"></div></div>
            </div>
          </div>
        </div>
        ${inlineDisableConfirmHtml}
        <div class="dev-b-body">
          <div class="dt-kv-grid is-title-first is-2col">
            ${renderTitleFirstKvItemHtml({
              title: '绑定宿主机',
              stateText: escapeDeviceHtml(boundHostText),
              copyVal: !isGen1 && vtpm.kpConfigured ? escapeDeviceHtml(vtpm.signingThumbprint) : '',
              wide: true
            })}
            ${renderTitleFirstKvItemHtml({
              title: '状态文件',
              stateText: escapeDeviceHtml(vmgsText),
              copyVal: vmgsPath ? escapeDeviceHtml(vmgsPath) : '',
              revealVal: vmgsPath ? escapeDeviceHtml(vmgsPath) : '',
              wide: true
            })}
          </div>
        </div>
      </div>

      ${buildVtpmInfobarHtml({
        isGen1,
        isRunning,
        isShielded,
        kpMissing: kpMissingWhenEnabled
      })}
    </div>
  `;

  host.querySelectorAll('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });

  host.querySelector('#vtpmOpenSettingsBtn')?.addEventListener('click', () => {
    state.vtpmConfirmDisable = false;
    state.vtpmMode = 'settings';
    state.vtpmSettingsTab = 'keys';
    rerender();
  });

  host.querySelector('#vtpmEnableSwitch')?.addEventListener('click', async () => {
    if (!canToggleTpm) return;
    if (isTpmEnabled) {
      state.vtpmConfirmDisable = !state.vtpmConfirmDisable;
      rerender();
      return;
    }
    if (isLiveVtpm) {
      try {
        await ctx.serverAdapter.saveSecuritySetting(vm.id, 'tpmEnabled', true);
        adv.tpmEnabled = true;
        state.vtpmConfirmDisable = false;
        await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.('已启用 vTPM');
      } catch (err) {
        showNotice?.(err?.message || '启用 vTPM 失败', 'error');
      }
      return;
    }
    adv.tpmEnabled = true;
    ensureVtpmHostKeyForVm(state, vm, INITIAL_VTPM_BY_VM);
    state.vtpmConfirmDisable = false;
    rerender();
    showNotice?.('已启用 vTPM');
  });

  host.querySelector('#vtpmDisableCancelBtn')?.addEventListener('click', () => {
    state.vtpmConfirmDisable = false;
    rerender();
  });

  host.querySelector('#vtpmDisableConfirmBtn')?.addEventListener('click', async () => {
    if (!canToggleTpm) return;
    if (isLiveVtpm) {
      try {
        await ctx.serverAdapter.saveSecuritySetting(vm.id, 'tpmEnabled', false);
        adv.tpmEnabled = false;
        adv.encryptState = false;
        adv.bindHostTpm = false;
        state.vtpmConfirmDisable = false;
        await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.('已关闭 vTPM');
      } catch (err) {
        showNotice?.(err?.message || '关闭 vTPM 失败', 'error');
      }
      return;
    }
    adv.tpmEnabled = false;
    adv.encryptState = false;
    adv.bindHostTpm = false;
    state.vtpmConfirmDisable = false;
    rerender();
    showNotice?.('已关闭 vTPM');
  });

  host.querySelector('#vtpmRebindHostBtn')?.addEventListener('click', async () => {
    if (isGen1 || isRunning) return;
    if (isLiveVtpm) {
      try {
        await ctx.serverAdapter.reissueVtpmKey(vm.id);
        await ctx.refreshVm?.(vm.id);
        rerender();
        showNotice?.('已重新绑定到当前宿主机');
      } catch (err) {
        showNotice?.(err?.message || '重新绑定宿主机失败', 'error');
      }
      return;
    }
    bindVtpmToCurrentHost(vtpm, vm);
    rerender();
    showNotice?.('已重新绑定到当前宿主机');
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}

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
  const t = raw.toUpperCase();
  if (!raw) return '--';
  if (t === 'DISPLAY') return '显示适配器';
  if (t === 'COMPUTEACCELERATOR') return '计算加速器';
  if (t === 'NET' || t === 'NETCLIENT') return '网络适配器';
  if (t === 'MODEM') return '调制解调器';
  if (t === 'BLUETOOTH') return '蓝牙设备';
  if (t === 'USB' || t === 'USBDEVICE') return 'USB 控制器';
  if (t === 'DISKDRIVE') return '磁盘驱动器';
  if (t === 'SCSIADAPTER' || t === 'HDC') return '存储控制器';
  if (t === 'MEDIA' || t === 'SOUND' || t === 'AUDIOENDPOINT') return '音视频设备';
  if (t === 'CAMERA' || t === 'IMAGE') return '摄像头';
  if (t === 'HIDCLASS' || t === 'KEYBOARD' || t === 'MOUSE') return '输入设备';
  if (t === 'PORTS') return '端口设备';
  if (t === 'MULTIPORTSERIAL') return '多口串口控制器';
  if (t === 'MULTIFUNCTION') return '多功能设备';
  if (t === 'SENSOR') return '传感器';
  if (t === 'SECURITYDEVICES') return '安全设备';
  if (t === 'SMARTCARDREADER') return '智能卡读卡器';
  if (t === 'SYSTEM') return '系统设备';
  return raw;
}

function resolvePcieShortClassLabel(classType = '') {
  const raw = String(classType).trim();
  const t = raw.toUpperCase();
  if (!raw) return '--';
  if (t === 'DISPLAY') return '显示';
  if (t === 'COMPUTEACCELERATOR') return '算力';
  if (t === 'NET' || t === 'NETCLIENT') return '网络';
  if (t === 'MODEM') return '调制解调器';
  if (t === 'BLUETOOTH') return '蓝牙';
  if (t === 'USB' || t === 'USBDEVICE') return 'USB';
  if (t === 'DISKDRIVE') return '磁盘';
  if (t === 'SCSIADAPTER' || t === 'HDC') return '存储';
  if (t === 'MEDIA' || t === 'SOUND' || t === 'AUDIOENDPOINT') return '音视频';
  if (t === 'CAMERA' || t === 'IMAGE') return '摄像头';
  if (t === 'HIDCLASS' || t === 'KEYBOARD' || t === 'MOUSE') return '输入';
  if (t === 'PORTS') return '端口';
  if (t === 'MULTIPORTSERIAL') return '串口';
  if (t === 'MULTIFUNCTION') return '多功能';
  if (t === 'SENSOR') return '传感器';
  if (t === 'SECURITYDEVICES') return '安全';
  if (t === 'SMARTCARDREADER') return '智能卡';
  if (t === 'SYSTEM') return '系统';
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
      const tag = resolvePcieShortClassLabel(item.cls);
      return `
        <div class="pcie-subdev-row">
          <div class="pcie-subdev-main">
            ${renderPcieClassIconHtml(item.cls, item.name, 'pcie-subdev-icon')}
            <span class="pcie-subdev-name" title="${escapeDeviceHtml(displayName)}">${escapeDeviceHtml(displayName)}</span>
          </div>
          <span class="pcie-subdev-badge">${escapeDeviceHtml(tag)}</span>
        </div>
      `;
    })
    .join('');
  return `
    <div class="dt-kv-item is-wide">
      <div class="dt-kv-head">
        <div class="dt-kv-title">包含设备</div>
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
    const prevExp = new Map(((state.pcieDevicesByVm || {})[vm.id] || []).map((x) => [x.id, Boolean(x.expanded)]));
    state.pcieDevicesByVm ||= {};
    state.pcieDevicesByVm[vm.id] = (Array.isArray(ctx.livePcieDevices) ? ctx.livePcieDevices : []).map((d) => ({
      ...d,
      expanded: prevExp.get(d.id) || false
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
  const running = Boolean(vm.running);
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
        const failReason = String(hd.passthroughError || '').trim();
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
      curP.activeIdx = curP.failed ? 2 : curP.steps.length;
      curP.done = true;
      if (failures.length === 0) {
        clearPcieTimer();
        state.pcieProgress = null;
        state.pcieSelectedHostIds = [];
        state.pcieMode = 'list';
        rerender();
        showNotice?.(`已为 ${vm.name} 添加 ${succeeded.length} 个 PCIe 设备`);
        return;
      }
      rerender();

      if (failures.length > 0) {
        const header =
          succeeded.length > 0
            ? `已为 ${vm.name} 分配 ${succeeded.length} 个设备，${failures.length} 个设备直通失败`
            : `${failures.length === 1 ? failures[0].name : `${failures.length} 个设备`} 直通失败`;
        const details = failures.map((f) => `${f.name}：${f.reason}`);
        const noticeText =
          failures.length === 1 && succeeded.length === 0
            ? `${failures[0].name} 直通失败：${failures[0].reason}`
            : `${header}\n${details.join('\n')}`;
        showNotice?.(noticeText, 'error');
      }
    }, 600);
  };

  const runLivePcieSessionQueue = async (selectedHostObjs) => {
    clearPcieTimer();
    const isLivePcie = Boolean(ctx.isLive && ctx.serverAdapter);
    if (!isLivePcie) return false;
    state.pcieMode = 'progress';
    state.pcieProgress = {
      steps: ['关闭虚拟机', '参数调整', '添加设备'],
      activeIdx: 0,
      done: false,
      failed: false,
      partialFailed: false,
      succeededNames: [],
      failures: [],
      decision: null,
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
          const st = await p.liveSession.advance(p.nextDecision || null);
          p.nextDecision = null;
          p.liveState = st;
          const stepName = String(st?.step ?? st?.Step ?? 'Completed');
          if (st?.requiresDecision || st?.RequiresDecision || stepName.startsWith('Confirm')) {
            if (stepName === 'ConfirmCompanions' || stepName === '3') p.decision = 'ConfirmCompanions';
            else p.decision = 'PowerOff';
            p.decisionMessage = String(st?.message ?? st?.Message ?? '需要确认后继续');
            p.decisionRequestId = st?.requestId ?? st?.RequestId ?? null;
            rerender();
            return;
          }
          await p.liveSession.release().catch(() => {});
          p.liveSession = null;
          p.liveQueue.shift();
          if (stepName === 'Failed' || stepName === '6' || stepName === 'Cancelled' || stepName === '5') {
            p.failures.push({ name: hd.name, reason: String(st?.message ?? st?.Message ?? '分配失败') });
          } else {
            p.succeededNames.push(hd.name);
          }
        } catch (err) {
          if (p.liveSession) {
            await p.liveSession.release().catch(() => {});
            p.liveSession = null;
          }
          p.liveQueue.shift();
          p.failures.push({ name: hd.name, reason: err?.message || '分配失败' });
        }
      }
      p.activeIdx = p.failures.length > 0 && p.succeededNames.length === 0 ? 2 : p.steps.length;
      p.failed = p.failures.length > 0 && p.succeededNames.length === 0;
      p.partialFailed = p.failures.length > 0 && p.succeededNames.length > 0;
      p.done = true;
      await ctx.refreshVm?.(vm.id);
      if (p.failures.length === 0) {
        state.pcieProgress = null;
        state.pcieSelectedHostIds = [];
        state.pcieMode = 'list';
        rerender();
        showNotice?.(`已为 ${vm.name} 添加 ${p.succeededNames.length} 个 PCIe 设备`);
      } else {
        rerender();
        showNotice?.(p.failures.map((f) => `${f.name}：${f.reason}`).join('\n'), 'error');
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
      steps: ['关闭虚拟机', '参数调整', '添加设备'],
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

      if (p.activeIdx === 0 && !p.powerChecked) {
        p.powerChecked = true;
        if (vm.running) {
          if (p.needsStaticConfig) {
            p.decision = 'PowerOff';
            rerender();
            return;
          }
          p.powerSkipped = true;
        }
      }

      if (p.activeIdx === 1 && !p.mmioChecked) {
        p.mmioChecked = true;
        if (!state.pcieMmioExpandedByVm) state.pcieMmioExpandedByVm = {};
        state.pcieMmioExpandedByVm[vm.id] = true;
      }

      if (p.activeIdx === 2 && !p.safetyChecked) {
        p.safetyChecked = true;
        if (!p.companionPrompted && p.companions.length > 0) {
          p.companionPrompted = true;
          p.decision = 'ConfirmCompanions';
          rerender();
          return;
        }
      }

      if (p.activeIdx === 2) {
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
        `<button class="winui-btn" id="pcieFlowCancelBtn" type="button">返回</button><button class="winui-btn accent" id="pcieFlowPowerOffBtn" type="button">关机并继续</button>`,
        null
      );
    } else {
      ctx.setPageTabsTrailingAction?.('', null);
    }
    if (p.decision === 'ConfirmCompanions') {
      const companionRowsHtml = (p.companions || [])
        .map(
          (comp) => `
            <div class="dev-task-row" style="padding:10px 14px;column-gap:12px;">
              <div class="dev-task-icon">${renderPcieClassIconHtml(comp.classType, comp.name, '', 'font-size:16px;color:var(--TextFillColorPrimaryBrush);')}</div>
              <div style="min-width:0;">
                <div style="font-size:13.5px;font-weight:400;color:var(--TextFillColorPrimaryBrush);white-space:nowrap;overflow:hidden;text-overflow:ellipsis;">${escapeDeviceHtml(comp.name)}</div>
              </div>
              <span class="dev-picker-tag">关联设备</span>
            </div>
          `
        )
        .join('');
      decisionBoxHtml = `
        <div class="dev-inline-decision">
          <div style="font-size:13px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">检测到关联设备，是否一并分配给 ${escapeDeviceHtml(vm.name)}？</div>
          <div class="dev-picker-list">${companionRowsHtml}</div>
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="pcieFlowGpuOnlyBtn" type="button">跳过</button><button class="winui-btn accent" id="pcieFlowContinueBtn" type="button">确定</button>`,
        null
      );
    }

    const rowsHtml = p.steps
      .map((label, idx) => {
        const isLastStep = idx === p.steps.length - 1;
        const failedStep = isLastStep && p.failed;
        const partialStep = isLastStep && p.partialFailed;
        const hasStepError = failedStep || partialStep;
        const isSkipped = idx === 0 && Boolean(p.powerSkipped) && idx !== p.activeIdx;
        const done = !isSkipped && !hasStepError && (p.done || idx < p.activeIdx);
        const active = !p.done && idx === p.activeIdx;
        const iconHtml = isSkipped
          ? '<span class="fi" style="font-size:15px;color:var(--TextFillColorTertiaryBrush);">&#xE738;</span>'
          : hasStepError
            ? '<span class="fi" style="font-size:17px;color:#F1707A;">&#xEA39;</span>'
            : done
              ? '<span class="fi" style="font-size:18px;color:#3CCB5F;">&#xEC61;</span>'
              : active
                ? '<span class="dev-spinner" aria-hidden="true"></span>'
                : '<span class="fi" style="font-size:17px;color:var(--TextFillColorTertiaryBrush);">&#xEA3A;</span>';
        const rowRightHtml =
          active && idx === inlineActionsStepIdx
            ? inlineActionsHtml
            : partialStep
              ? `<span class="dev-status-muted">部分失败（已分配 ${p.succeededNames.length} 个）</span>`
              : failedStep
                ? '<span class="dev-status-muted">直通失败</span>'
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
          `<button class="winui-btn" id="pcieFlowDoneBtn" type="button">返回</button>`,
          null
        );
      } else {
        ctx.setPageTabsTrailingAction?.(
          `<button class="winui-btn" id="pcieFlowCancelBtn" type="button" disabled>返回</button>`,
          null
        );
      }
    }
    host.innerHTML = `
      <div class="dev-stack">
        <div class="dev-task-list">${rowsHtml}</div>
      </div>
    `;

    const advanceAfterDecision = () => {
      if (ctx.isLive && p.resumeLive && p.decisionRequestId) {
        const approve = p.decision === 'ConfirmCompanions' ? Boolean(p.approveCompanions) : true;
        p.decision = null;
        p.nextDecision = { requestId: p.decisionRequestId, approve };
        p.decisionRequestId = null;
        rerender();
        void p.resumeLive();
        return;
      }
      p.decision = null;
      if (p.activeIdx === 0) {
        vm.running = false;
        p.activeIdx = 1;
        rerender();
        state.pcieTaskTimer = setTimeout(() => {
          const curP = state.pcieProgress;
          if (!curP || state.pcieMode !== 'progress') return;
          curP.mmioChecked = true;
          curP.activeIdx = 2;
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
      advanceAfterDecision();
    });

    (document.getElementById('pcieFlowContinueBtn') || host.querySelector('#pcieFlowContinueBtn'))?.addEventListener('click', () => {
      if (p.decision === 'ConfirmCompanions') {
        p.approveCompanions = true;
      }
      advanceAfterDecision();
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
      return Boolean(other?.running);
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
          tagHtml = `<span class="dev-picker-tag">使用中</span>`;
        } else if (hd.canPassthrough === false) {
          const reasonText = hd.unavailabilityReason || '当前不可作为直通设备';
          tagHtml = `<span class="dev-picker-tag-wrap" data-stop-prop><span class="dev-picker-tag">不可直通</span><button class="setting-info-btn" style="width:22px;height:22px;padding:0;" data-info-desc="${escapeDeviceHtml(reasonText)}" title="${escapeDeviceHtml(reasonText)}" type="button"><span class="fi" style="font-size:14px;">&#xE946;</span></button></span>`;
        } else if (hd.ownerKind === 'vm') {
          const vmName = hd.ownerVmName || hd.ownerVmId;
          tagHtml = `<span class="dev-picker-tag" title="由 ${escapeDeviceHtml(vmName)} 使用，选中后可转移到当前虚拟机">其他虚拟机使用中</span>`;
        } else {
          tagHtml = `<span class="dev-picker-tag">可分配</span>`;
        }

        const kvItems = expanded
          ? [
              renderTitleFirstKvItemHtml({ title: '类别', stateText: resolvePcieClassLabel(hd.classType || hd.displayClassType) }),
              renderTitleFirstKvItemHtml({ title: '制造商', stateText: hd.vendor || '--' }),
              renderPcieIncludedDevicesKvHtml(hd.includedDevices),
              renderTitleFirstKvItemHtml({ title: '实例 ID', stateText: hd.instanceId || '--', copyVal: hd.instanceId || '', wide: true }),
              renderTitleFirstKvItemHtml({ title: 'PCIe 路径', stateText: hd.path || '--', copyVal: hd.path || '', wide: true })
            ].join('')
          : '';

        return `
          <div class="dev-b-card ${expanded ? 'is-expanded' : ''} ${sel ? 'is-selected' : ''} ${!selectable ? 'is-disabled' : ''}">
            <div class="dev-b-head" ${selectable ? `data-pcie-pick="${escapeDeviceHtml(hd.id)}" style="cursor:pointer;"` : ''}>
              <div class="${sel ? 'is-selected' : ''}" style="display:flex;align-items:center;gap:12px;flex-shrink:0;">
                <span class="dev-checkbox" style="${selectable ? '' : 'opacity:0.35;'}">${sel ? '<span class="fi">&#xE73E;</span>' : ''}</span>
                <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;">
                  ${renderPcieClassIconHtml(hd.classType, hd.name)}
                </div>
              </div>
              <div class="dev-b-identity">
                <div class="dev-b-title" style="font-weight:400;">${escapeDeviceHtml(hd.name)}</div>
              </div>
              <div class="dev-b-actions">
                ${tagHtml}
                <button class="round-icon-btn" data-stop-prop data-pcie-pool-toggle="${escapeDeviceHtml(hd.id)}" type="button" title="${expanded ? '收起详情' : '展开详情'}" style="width:28px;height:28px;">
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
      `<button class="winui-btn" id="pcieAddBackBtn" type="button">返回</button><button class="winui-btn accent" id="pcieAddConfirmBtn" type="button" ${selectedHostObjs.length === 0 ? 'disabled' : ''}>添加</button>`,
      null
    );

    host.innerHTML = `
      <div class="dev-stack">
        ${
          sortedHostPool.length === 0
            ? `<div class="host-exp-muted" style="padding:12px 4px;">没有可列出的 PCIe 设备</div>`
            : `<div style="display:flex;flex-direction:column;gap:8px;">${poolCardsHtml}</div>`
        }
      </div>
    `;

    host.querySelectorAll('[data-stop-prop]').forEach((el) => {
      el.addEventListener('click', (e) => e.stopPropagation());
    });

    host.querySelectorAll('[data-pcie-pick]').forEach((el) => {
      el.addEventListener('click', (e) => {
        if (e.target.closest('[data-stop-prop]')) return;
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
            showNotice?.(`已将 ${hd.name} 归还给宿主机`);
          } catch (err) {
            btn.disabled = false;
            showNotice?.(err?.message || `归还 ${hd.name} 失败`, 'error');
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
          <div class="dev-add-card-title">添加 PCIe 设备</div>
        </div>
      </div>
    </button>
  `;

  const cardsHtml =
    devices.length === 0
      ? addRowHtml(true)
      : devices
          .map((d, idx) => {
            const expanded = d.expanded === true;

            const kvItems = [
              renderTitleFirstKvItemHtml({ title: '类别', stateText: resolvePcieClassLabel(d.classType) }),
              renderTitleFirstKvItemHtml({ title: '制造商', stateText: d.vendor || '--' }),
              renderPcieIncludedDevicesKvHtml(d.includedDevices),
              renderTitleFirstKvItemHtml({ title: '实例 ID', stateText: d.instanceId || '--', copyVal: d.instanceId || '', wide: true }),
              renderTitleFirstKvItemHtml({ title: 'PCIe 路径', stateText: d.path || '--', copyVal: d.path || '', wide: true })
            ].join('');

            return `
              <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
                <div class="dev-b-head" data-pcie-toggle="${idx}">
                  <div class="tc-head-icon-box" style="width:38px;height:38px;font-size:17px;">
                    ${renderPcieClassIconHtml(d.classType, d.name)}
                  </div>
                  <div class="dev-b-identity">
                    <div class="dev-b-title" style="font-weight:400;">${escapeDeviceHtml(d.name)}</div>
                  </div>
                  <div class="dev-b-actions" data-stop-prop>
                    <button class="round-icon-btn" title="断开直通并归还宿主机" data-pcie-remove="${idx}" type="button">
                      <span class="fi fi-fluent" style="font-size:16px;">&#xF60A;</span>
                    </button>
                    <span class="dev-b-chevron"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></span>
                  </div>
                </div>
                ${
                  expanded
                    ? `<div class="dev-b-body"><div class="dt-kv-grid is-title-first is-2col">${kvItems}</div></div>`
                    : ''
                }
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

  host.querySelectorAll('[data-pcie-toggle]').forEach((el) => {
    el.addEventListener('click', (e) => {
      if (e.target.closest('[data-stop-prop]')) return;
      const idx = Number(el.getAttribute('data-pcie-toggle'));
      if (!Number.isFinite(idx) || !devices[idx]) return;
      devices[idx].expanded = !devices[idx].expanded;
      rerender();
    });
  });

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
          showNotice?.('未找到宿主机侧 PCIe 设备信息', 'error');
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
          await s.advance(null);
          await ctx.refreshVm?.(vm.id);
          rerender();
          showNotice?.(`已断开 ${removed.name} 并归还给宿主机`);
        } catch (err) {
          btn.disabled = false;
          showNotice?.(err?.message || `归还 ${removed.name} 失败`, 'error');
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
      showNotice?.(`已断开 ${removed.name} 并归还给宿主机`);
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
