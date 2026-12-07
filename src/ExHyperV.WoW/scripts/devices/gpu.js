import { t, tf, tk } from '../i18n.js';
import {
  escapeDeviceHtml,
  formatStorageFileName,
  renderDeviceStepIconHtml,
  renderStorageInlineBannerHtml,
  sortPickerByAvailability,
  withFreshVmContext
} from './shared.js';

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

function renderGpuIconBadgeHtml(g, size = 38) {
  const vendorKey = resolveGpuVendorKey(g);
  const vectorPath = `/ui-design/gpu/${vendorKey}.svg`;
  return `<div class="dev-gpu-vector-box dev-gpu-vector-box--${vendorKey}" style="width:${size}px;height:${size}px;"><img src="${vectorPath}" alt="" draggable="false" /></div>`;
}

function renderUpdateIconSvg(size = 15) {
  return `<span class="fi" style="font-size:${size}px;" aria-hidden="true">&#xE898;</span>`;
}

function normalizeGpuDeviceTitle(name, isNpu) {
  const trimmed = String(name || '').trim();
  if (!trimmed || trimmed.toLowerCase() === 'unknown device') {
    return isNpu ? 'NPU' : 'GPU';
  }
  return trimmed;
}

function normalizeGpuPartitionOsType(raw) {
  const s = String(raw ?? '').trim();
  const map = {
    '0': 'Unknown',
    Unknown: 'Unknown',
    '1': 'Windows',
    Windows: 'Windows',
    '2': 'Linux',
    Linux: 'Linux',
    '3': 'EFI',
    EFI: 'EFI',
    '4': 'Other',
    Other: 'Other'
  };
  return map[s] || s || 'Other';
}

function formatGpuPartitionSize(p) {
  const rawBytes = p?.sizeInBytes ?? p?.SizeInBytes;
  const rawGiB = p?.sizeGiB ?? p?.SizeGiB;
  let gib = NaN;
  if (rawBytes != null && rawBytes !== '' && Number.isFinite(Number(rawBytes))) {
    const b = Number(rawBytes);
    if (b <= 0) return '0 B';
    gib = b / 1073741824;
  } else if (rawGiB != null && rawGiB !== '' && Number.isFinite(Number(rawGiB))) {
    gib = Number(rawGiB);
    if (gib <= 0) return '0 B';
  }
  if (!Number.isFinite(gib)) return '--';
  if (gib >= 1024) return `${(gib / 1024).toFixed(1)} TB`;
  if (gib >= 1) return `${gib.toFixed(1)} GB`;
  const mib = gib * 1024;
  if (mib >= 1) return `${mib.toFixed(1).replace(/\.0$/, mib < 10 ? '.0' : '')} MB`;
  return `${Math.max(1, Math.round(mib * 1024))} KB`;
}

function normalizeGpuDeployState(raw) {
  const s = String(raw ?? '').trim();
  const map = {
    '0': 'Created',
    Created: 'Created',
    '1': 'Running',
    Running: 'Running',
    '2': 'WaitingForDecision',
    WaitingForDecision: 'WaitingForDecision',
    '3': 'Completed',
    Completed: 'Completed',
    '4': 'Failed',
    Failed: 'Failed',
    '5': 'Cancelled',
    Cancelled: 'Cancelled',
    '6': 'CleanupRequired',
    CleanupRequired: 'CleanupRequired'
  };
  return map[s] || s;
}

function getGuestSetupCommand(snap) {
  return String(snap?.guestSetupCommand ?? snap?.GuestSetupCommand ?? '').trim();
}

function hasGpuAllowedAction(snap, name, numVal) {
  const actions = snap?.allowedActions ?? snap?.AllowedActions;
  if (!Array.isArray(actions)) return false;
  return actions.some((a) => a === name || a === numVal || String(a) === String(numVal));
}

function isEligibleGpuPartition(p) {
  return Boolean(p && !p.locked && (p.osType === 'Windows' || p.osType === 'Linux'));
}

function resolveDeviceMemoryDisplay(g) {
  const isNpu = String(g?.deviceKind || '').toLowerCase() === 'npu';
  const rawDedicated = String(g?.memoryText || '').replace(/,/g, '').trim();
  const rawShared = String(g?.sharedMemoryText || '').replace(/,/g, '').trim();
  if (isNpu) {
    const val = rawShared || (rawDedicated && rawDedicated !== '--' ? rawDedicated : '--');
    return { title: t('共享内存'), value: val, copy: val !== '--' ? val : '' };
  }
  const dedicatedBytes = Number(g?.dedicatedMemoryBytes ?? g?.dedicatedBytes ?? g?.memoryBytes);
  const isUmaByBytes = Number.isFinite(dedicatedBytes) && dedicatedBytes > 0 && dedicatedBytes <= 512 * 1024 * 1024;
  const m = rawDedicated.match(/^([\d.]+)\s*(TB|TiB|GB|GiB|MB|MiB)$/i);
  let dedicatedMib = 0;
  if (m) {
    const n = parseFloat(m[1]) || 0;
    const u = m[2].toUpperCase();
    dedicatedMib = u.startsWith('T') ? n * 1024 * 1024 : u.startsWith('G') ? n * 1024 : n;
  }
  const isUma = isUmaByBytes || (dedicatedMib > 0 && dedicatedMib <= 512);
  const val = isUma && rawShared && rawShared !== '--'
    ? rawShared
    : (rawDedicated && rawDedicated !== '--' ? rawDedicated : (rawShared || '--'));
  return { title: t('显存'), value: val, copy: val !== '--' ? val : '' };
}

function normalizeWowGpuKey(raw) {
  let s = String(raw || '').trim().toUpperCase();
  if (s.startsWith('\\\\?\\')) s = s.slice(4);
  const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
  if (brace >= 0) s = s.slice(0, brace);
  return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
}

function resolveGpuDriverDisplay(g, hostGpus, gpuDriverMismatch, isLive = false) {
  const targetKey = normalizeWowGpuKey(g.instanceId);
  const matchedHost = targetKey
    ? (hostGpus || []).find((h) => h.instanceId && normalizeWowGpuKey(h.instanceId) === targetKey)
    : null;
  const rawGuest = typeof g.guestDriverVersion === 'string'
    ? g.guestDriverVersion.trim()
    : (typeof g.driverVersion === 'string' ? g.driverVersion.trim() : '');
  const hasRecordedGuest = Boolean(rawGuest && rawGuest !== '--' && rawGuest !== '未部署' && rawGuest !== t('未部署'));
  const matchedHostVer =
    typeof matchedHost?.driverVersion === 'string' && matchedHost.driverVersion.trim() && matchedHost.driverVersion.trim() !== '--'
      ? matchedHost.driverVersion.trim()
      : (typeof g.hostDriverVersion === 'string' && g.hostDriverVersion.trim() && g.hostDriverVersion.trim() !== '--'
        ? g.hostDriverVersion.trim()
        : '');
  const guestDriver = hasRecordedGuest ? rawGuest : '--';
  const hostDriver = matchedHostVer || (hasRecordedGuest ? rawGuest : '');
  const cardMismatch = Boolean(g.hasDriverUpdate) || Boolean(matchedHostVer && (!hasRecordedGuest || matchedHostVer !== rawGuest));
  const hasDriverUpdate = isLive
    ? cardMismatch
    : Boolean(cardMismatch || (gpuDriverMismatch && Boolean(hostDriver)));
  const driverText = hasDriverUpdate && hostDriver ? tf('{0}（宿主机 {1}）', guestDriver, hostDriver) : guestDriver;
  return {
    guestDriver,
    hasRecordedGuest,
    hostDriver,
    hasDriverUpdate,
    driverText,
    copyValue: hasRecordedGuest ? rawGuest : ''
  };
}

function markVmGpuDriversDeployed(assigns, hostGpus) {
  (assigns || []).forEach((item) => {
    const targetKey = normalizeWowGpuKey(item.instanceId);
    const matchedHost = targetKey
      ? (hostGpus || []).find((h) => h.instanceId && normalizeWowGpuKey(h.instanceId) === targetKey)
      : null;
    if (matchedHost?.driverVersion) {
      item.driverVersion = matchedHost.driverVersion;
      item.guestDriverVersion = matchedHost.driverVersion;
    }
  });
}

function renderAddGpuRowCardHtml(isEmpty = false, isNpu = false) {
  const label = isNpu ? t('添加 NPU') : t('添加 GPU');
  return `
    <button class="dev-add-card-row ${isEmpty ? 'is-empty' : ''}" id="gpuOpenSelectBtn" type="button">
      <div class="dev-add-card-left">
        <div class="dev-add-card-badge"><span class="fi">&#xE710;</span></div>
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
    throw new Error(t('当前浏览器不支持解析压缩包内容'));
  }
  const stream = new Blob([slice]).stream().pipeThrough(new DecompressionStream('deflate-raw'));
  const buf = await new Response(stream).arrayBuffer();
  return new Uint8Array(buf);
}

async function parseZipEntries(buffer) {
  const len = buffer.byteLength;
  if (len < 22) throw new Error(t('文件大小异常，不是有效的 ZIP 压缩包'));
  const view = new DataView(buffer);
  const minOffset = Math.max(0, len - 65557);
  let eocdPos = -1;
  for (let i = len - 22; i >= minOffset; i -= 1) {
    if (view.getUint32(i, true) === 0x06054b50) {
      eocdPos = i;
      break;
    }
  }
  if (eocdPos < 0) throw new Error(t('文件损坏或不是有效的 ZIP 压缩包'));
  const totalEntries = view.getUint16(eocdPos + 10, true);
  const cdSize = view.getUint32(eocdPos + 12, true);
  const cdOffset = view.getUint32(eocdPos + 16, true);
  if (cdOffset + cdSize > len) throw new Error(t('ZIP 目录索引超出文件范围'));

  const entries = new Map();
  const decoder = new TextDecoder('utf-8');
  let cursor = cdOffset;
  for (let i = 0; i < totalEntries && cursor + 46 <= cdOffset + cdSize; i += 1) {
    if (view.getUint32(cursor, true) !== 0x02014b50) {
      throw new Error(t('ZIP 中央目录记录损坏'));
    }
    const method = view.getUint16(cursor + 10, true);
    const compSize = view.getUint32(cursor + 20, true);
    const uncompSize = view.getUint32(cursor + 24, true);
    const nameLen = view.getUint16(cursor + 28, true);
    const extraLen = view.getUint16(cursor + 30, true);
    const commentLen = view.getUint16(cursor + 32, true);
    const localHeaderOffset = view.getUint32(cursor + 42, true);
    if (compSize === 0xffffffff || uncompSize === 0xffffffff) {
      throw new Error(t('不支持超限 ZIP64 分卷条目'));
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
          throw new Error(tf('条目头损坏：{0}', name));
        }
        const lfNameLen = view.getUint16(localHeaderOffset + 26, true);
        const lfExtraLen = view.getUint16(localHeaderOffset + 28, true);
        const dataStart = localHeaderOffset + 30 + lfNameLen + lfExtraLen;
        if (dataStart + compSize > len) {
          throw new Error(tf('条目数据截断：{0}', name));
        }
        const rawSlice = new Uint8Array(buffer, dataStart, compSize);
        if (method === 0) return rawSlice;
        if (method === 8) return decompressDeflateRaw(rawSlice);
        throw new Error(tf('不支持的压缩算法 ({0})：{1}', method, name));
      }
    });
    cursor += 46 + nameLen + extraLen + commentLen;
  }
  if (entries.size === 0) throw new Error(t('压缩包内没有任何文件'));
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
    throw new Error(tf('二进制格式异常：{0}', label));
  }
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const eType = view.getUint16(16, true);
  const eMachine = view.getUint16(18, true);
  const expectedMachine = expectedArch === 'aarch64' ? 183 : 62;
  if (!allowedTypes.includes(eType) || eMachine !== expectedMachine) {
    throw new Error(tf('ELF 架构不匹配：{0}', label));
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
      return { ok: false, error: tf('非有效的 linuxpv 部署包，缺少：{0}', missing.slice(0, 3).join(t('、'))) };
    }

    const decoder = new TextDecoder('utf-8');
    let meta;
    try {
      meta = JSON.parse(decoder.decode(await entries.get('manifest.json').readBytes()));
    } catch {
      return { ok: false, error: t('manifest.json 解析失败，文件可能已损坏') };
    }
    if (meta?.schemaVersion !== 1 && meta?.schemaVersion !== 2) {
      return { ok: false, error: tf('不支持的部署包格式版本 ({0})', meta?.schemaVersion ?? t('未知')) };
    }
    if (meta.arch !== 'x86_64' && meta.arch !== 'aarch64') {
      return { ok: false, error: tf('部署包架构标识无效 ({0})', meta.arch || t('空')) };
    }
    if (expectedArch && meta.arch !== expectedArch) {
      return { ok: false, error: tf('部署包架构为 {0}，与当前虚拟机 ({1}) 不匹配', meta.arch, expectedArch) };
    }
    if (!Array.isArray(meta.kernels) || meta.kernels.length === 0) {
      return { ok: false, error: t('manifest.json 缺少预编译内核索引 (kernels)') };
    }

    let indexList;
    try {
      indexList = JSON.parse(decoder.decode(await entries.get('prebuilt/index.json').readBytes()));
    } catch {
      return { ok: false, error: t('prebuilt/index.json 解析失败，文件可能已损坏') };
    }
    if (!Array.isArray(indexList) || indexList.length === 0) {
      return { ok: false, error: t('prebuilt/index.json 内容为空') };
    }

    for (const libName of ['libdxcore.so', 'libd3d12.so', 'libd3d12core.so']) {
      const libBytes = await entries.get(`lib/${libName}`).readBytes();
      assertElfArch(libBytes, meta.arch, [3], `lib/${libName}`);
      const expectedHash = meta.libraries?.[libName];
      const actualHash = await computeSha256Hex(libBytes);
      if (expectedHash && actualHash && actualHash !== expectedHash) {
        return { ok: false, error: tf('运行库校验和失败：{0}', libName) };
      }
    }

    const probeBytes = await entries.get('guest/d3d12-compute').readBytes();
    assertElfArch(probeBytes, meta.arch, [2, 3], 'guest/d3d12-compute');
    const probeHash = await computeSha256Hex(probeBytes);
    if (meta.probeSha256 && probeHash && probeHash !== meta.probeSha256) {
      return { ok: false, error: t('计算探针校验和失败：guest/d3d12-compute') };
    }

    const sampleKernels = meta.kernels.slice(0, 3);
    for (const kernelEntry of sampleKernels) {
      const modPath = `prebuilt/${meta.arch}/${kernelEntry.release}/dxgkrnl.ko`;
      const modItem = entries.get(modPath);
      if (!modItem) {
        return { ok: false, error: tf('缺少预编译内核模块：{0}', modPath) };
      }
      const modBytes = await modItem.readBytes();
      assertElfArch(modBytes, meta.arch, [1], modPath);
      const modHash = await computeSha256Hex(modBytes);
      if (kernelEntry.sha256 && modHash && modHash !== kernelEntry.sha256) {
        return { ok: false, error: tf('内核模块校验和失败：{0}', kernelEntry.release) };
      }
    }

    return {
      ok: true,
      arch: meta.arch,
      version: meta.version || '',
      kernelCount: meta.kernels.length
    };
  } catch (err) {
    return { ok: false, error: err?.message || t('部署包校验失败，请确认压缩包完整有效') };
  }
}

function inspectLocalBundlePathOnly(pathStr, expectedArch) {
  const trimmed = String(pathStr || '').trim();
  const fileName = trimmed.split(/[\\/]/).pop() || '';
  if (!trimmed || !/\.zip$/i.test(fileName)) {
    return { ok: false, error: t('部署包文件需为 .zip 压缩包') };
  }
  const lower = fileName.toLowerCase();
  if (!lower.includes('linuxpv') && !lower.includes('gpupv')) {
    return { ok: false, error: t('无法识别为 linuxpv 部署包，请使用“浏览”选择有效 .zip 并核验内容') };
  }
  const hasArmHint = /(aarch64|arm64)/i.test(lower);
  const hasX64Hint = /(x86_64|amd64|x64)/i.test(lower);
  if (expectedArch === 'x86_64' && hasArmHint && !hasX64Hint) {
    return { ok: false, error: t('部署包架构为 aarch64，与当前虚拟机 (x86_64) 不匹配') };
  }
  if (expectedArch === 'aarch64' && hasX64Hint && !hasArmHint) {
    return { ok: false, error: t('部署包架构为 x86_64，与当前虚拟机 (aarch64) 不匹配') };
  }
  if (/(invalid|corrupt|broken|bad)/i.test(lower)) {
    return { ok: false, error: t('部署包摘要校验失败或文件已损坏') };
  }
  return { ok: true };
}

function getDriverStepLabel(deployMode) {
  return deployMode === 'update-drivers' ? tk('升级驱动') : tk('安装驱动');
}

function getDeployStepsForMode(deployMode, targetOs, bundleSource = 'online', isNpu = false) {
  const assignStep = isNpu ? tk('添加 NPU') : tk('添加 GPU');
  if (deployMode === 'assign-only') {
    return [tk('参数调整'), assignStep];
  }
  const baseSteps =
    deployMode === 'update-drivers'
      ? [tk('关闭虚拟机'), tk('选择分区')]
      : [tk('关闭虚拟机'), tk('参数调整'), assignStep, tk('选择分区')];
  if (targetOs === 'windows') {
    return [...baseSteps, getDriverStepLabel(deployMode)];
  }
  if (targetOs === 'linux') {
    return bundleSource === 'local'
      ? [...baseSteps, tk('选择部署包'), tk('合成驱动'), tk('挂载光盘')]
      : [...baseSteps, tk('选择部署包'), tk('下载驱动'), tk('合成驱动'), tk('挂载光盘')];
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
  const effectiveDriverMismatch = ctx.isLive ? false : Boolean(state.gpuDriverMismatch);
  if (state.gpuMode !== 'select') {
    state._gpuEmptyPickerNoticeKey = '';
  }

  // =========================================================================
  // View 2: 选择宿主显卡 (Restrained WinUI 3)
  // =========================================================================
  const clearDeployTimer = () => {
    if (state.gpuDeployTimer) {
      clearTimeout(state.gpuDeployTimer);
      state.gpuDeployTimer = null;
    }
    if (state.gpuBundleInspectTimer) {
      clearTimeout(state.gpuBundleInspectTimer);
      state.gpuBundleInspectTimer = null;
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

  const shouldAutoReturnOnCompleted = (snap, refreshOk = true) => {
    if (!refreshOk || !snap || typeof snap !== 'object') return false;
    if (normalizeGpuDeployState(snap.state ?? snap.State) !== 'Completed') return false;
    const errText = String(snap.error ?? snap.Error ?? '').trim();
    const cleanupErr = String(snap.cleanupError ?? snap.CleanupError ?? '').trim();
    const hasPendingCleanup = Boolean(snap.hasPendingCleanup ?? snap.HasPendingCleanup);
    const outcomeUnknown = Boolean(snap.outcomeUnknown ?? snap.OutcomeUnknown);
    const isDriverSkipped = Boolean(snap.isDriverSkipped ?? snap.IsDriverSkipped);
    const hasLinuxCmd = Boolean(getGuestSetupCommand(snap));
    return !hasPendingCleanup && !outcomeUnknown && !isDriverSkipped && !hasLinuxCmd && !errText && !cleanupErr;
  };

  const resetLiveDeployState = () => {
    state.gpuDeployTargetOs = null;
    state.gpuDeployPendingFinish = null;
    state.gpuDeployProgressPct = null;
    state.gpuDeployProgressPhase = null;
    state.gpuDeployBundleError = '';
    state.gpuDeployFailedStepIdx = -1;
    state.gpuDeployLiveSnap = null;
    state.gpuDeployLiveSteps = null;
    state.gpuDeployLivePartitions = null;
    state._gpuLastSnapRevision = null;
    state._gpuLastNoticeSig = '';
    state._gpuLastBundleErrSig = '';
  };

  const mapLiveGpuSnapshot = (snap) => {
    if (!snap || typeof snap !== 'object') return;
    const rawRev = snap.revision ?? snap.Revision;
    const rev = rawRev != null && Number.isFinite(Number(rawRev)) ? Number(rawRev) : null;
    if (rev !== null && state._gpuLastSnapRevision !== null && rev < state._gpuLastSnapRevision) {
      return;
    }
    if (rev !== null) state._gpuLastSnapRevision = rev;
    state.gpuDeployLiveSnap = snap;
    const stateName = normalizeGpuDeployState(snap.state ?? snap.State);
    const pending = snap.pendingDecision ?? snap.PendingDecision ?? null;
    const rawKind = String(pending?.kind ?? pending?.Kind ?? '');
    if (Array.isArray(snap.steps ?? snap.Steps)) {
      state.gpuDeployLiveSteps = (snap.steps ?? snap.Steps).map((s) => ({
        name: String(s.name ?? s.Name ?? t('处理中')),
        description: String(s.description ?? s.Description ?? ''),
        type: String(s.type ?? s.Type ?? ''),
        status: String(s.status ?? s.Status ?? 'Pending')
      }));
    }
    const pct = snap.stepProgressPercent ?? snap.StepProgressPercent;
    state.gpuDeployProgressPct = Number.isFinite(Number(pct)) ? Number(pct) : null;
    const errText = String(snap.error ?? snap.Error ?? '').trim();
    const cleanupErr = String(snap.cleanupError ?? snap.CleanupError ?? '').trim();
    const bundleErr = String(snap.bundleError ?? snap.BundleError ?? '').trim();
    const hasPendingCleanup = Boolean(snap.hasPendingCleanup ?? snap.HasPendingCleanup);
    const outcomeUnknown = Boolean(snap.outcomeUnknown ?? snap.OutcomeUnknown);
    state.gpuDeployBundleError = bundleErr || errText;

    const hasErrors = Boolean(errText || cleanupErr);
    const suppressCleanCancelNotice =
      Boolean(state._gpuSuppressCleanCancel) &&
      stateName === 'Cancelled' &&
      !hasErrors &&
      !hasPendingCleanup &&
      !outcomeUnknown;
    if (
      !suppressCleanCancelNotice &&
      (stateName === 'Failed' || stateName === 'CleanupRequired' || stateName === 'Cancelled' || hasErrors)
    ) {
      const noticeSig = `${rev ?? ''}|${stateName}|${errText}|${cleanupErr}|${outcomeUnknown ? 1 : 0}`;
      if (state._gpuLastNoticeSig !== noticeSig) {
        state._gpuLastNoticeSig = noticeSig;
        const title =
          stateName === 'Failed'
            ? t('部署失败')
            : stateName === 'CleanupRequired'
              ? outcomeUnknown
                ? t('原操作结果尚未确认')
                : t('仍有资源需要清理')
              : stateName === 'Cancelled'
                ? t('部署已取消')
                : t('状态提示');
        const severity =
          stateName === 'Failed' || stateName === 'CleanupRequired'
            ? 'error'
            : stateName === 'Cancelled'
              ? 'warning'
              : 'info';
        const errors = [...new Set([errText, cleanupErr].filter(Boolean))];
        showNotice?.(errors.length > 0 ? tf('{0}：{1}', title, errors.join(' ')) : title, severity);
      }
    }

    if (rawKind === 'PowerOff' || rawKind === '0') state.gpuDeployDecision = 'PowerOff';
    else if (rawKind === 'SelectPartition' || rawKind === '1') {
      state.gpuDeployDecision = 'SelectPartition';
      const parts = Array.isArray(pending?.partitions ?? pending?.Partitions) ? (pending.partitions ?? pending.Partitions) : [];
      state.gpuDeployLivePartitions = parts.map((p, idx) => {
        const locked = Boolean(p.isBitLocker ?? p.IsBitLocker);
        const osType = normalizeGpuPartitionOsType(p.osType ?? p.OsType);
        const typeDesc = String(p.typeDescription ?? p.TypeDescription ?? '').trim();
        const diskPath = String(p.diskPath ?? p.DiskPath ?? '').trim();
        const diskDisplay = String(p.diskDisplayName ?? p.DiskDisplayName ?? '').trim();
        const diskLabel = diskDisplay || (diskPath ? formatStorageFileName(diskPath, '--') : '--');
        return {
          id: String(p.id ?? p.Id ?? `part-${idx}`),
          title: locked ? t('BitLocker 加密分区') : (typeDesc || osType),
          diskLabel,
          diskPath,
          partitionNumber: Number(p.partitionNumber ?? p.PartitionNumber ?? idx + 1),
          osType,
          locked,
          sizeText: formatGpuPartitionSize(p)
        };
      });
      if (
        state.gpuDeployLivePartitions.length > 0 &&
        !state.gpuDeployLivePartitions.some((p) => p.id === state.gpuSelectedPartitionId)
      ) {
        const preferred = state.gpuDeployLivePartitions.find(isEligibleGpuPartition) || state.gpuDeployLivePartitions[0];
        state.gpuSelectedPartitionId = preferred.id;
      }
    } else if (rawKind === 'DriverFallback' || rawKind === '2') state.gpuDeployDecision = 'FallbackOptions';
    else if (rawKind === 'SelectLinuxBundle' || rawKind === '3') {
      state.gpuDeployTargetOs = 'linux';
      state.gpuDeployDecision = 'SelectBundle';
      if (bundleErr) {
        const bSig = `${rev ?? ''}|${bundleErr}`;
        if (state._gpuLastBundleErrSig !== bSig) {
          state._gpuLastBundleErrSig = bSig;
          showNotice?.(bundleErr, 'error');
        }
      }
    } else if (stateName === 'Completed') {
      if (getGuestSetupCommand(snap)) {
        state.gpuDeployTargetOs = 'linux';
        state.gpuDeployDecision = 'CompletedLinuxMount';
      } else {
        state.gpuDeployDecision = snap.isDriverSkipped || snap.IsDriverSkipped ? 'CompletedSkipped' : 'Completed';
      }
    } else if (stateName === 'Failed' || stateName === 'CleanupRequired') {
      state.gpuDeployDecision = 'Failed';
    } else if (stateName === 'Cancelled') {
      state.gpuDeployDecision = 'Cancelled';
    } else {
      state.gpuDeployDecision = 'Running';
    }
    rerender();
  };

  const finishLiveGpuStep = async (session, snap) => {
    mapLiveGpuSnapshot(snap);
    const stName = normalizeGpuDeployState(snap?.state ?? snap?.State);
    if (stName === 'Completed') {
      let refreshOk = true;
      try {
        await ctx.refreshVm?.(vm.id);
      } catch (err) {
        refreshOk = false;
        showNotice?.(tf('刷新 GPU 列表失败：{0}', err?.message || ''), 'warning');
      }
      if (shouldAutoReturnOnCompleted(snap, refreshOk) && state.gpuLiveSession === session) {
        await session.release().catch(() => {});
        state.gpuLiveSession = null;
        resetLiveDeployState();
        state.gpuMode = 'list';
        renderDashboardSummary?.();
        rerender();
        showNotice?.(t('已应用'));
      }
    } else if (stName === 'Cancelled' || stName === 'Failed' || stName === 'CleanupRequired') {
      try {
        await ctx.refreshVm?.(vm.id);
      } catch (err) {
        showNotice?.(tf('刷新 GPU 列表失败：{0}', err?.message || ''), 'warning');
      }
    }
  };

  const startLiveGpuSession = async (pickedHostGpus, deployMode) => {
    const coreModeMap = { 'add-with-drivers': 'AddWithDrivers', 'assign-only': 'AddWithoutDrivers', 'update-drivers': 'UpdateDrivers' };
    if (state.gpuLiveSession?.release) {
      await state.gpuLiveSession.release().catch(() => {});
      state.gpuLiveSession = null;
    }
    state.gpuDeployMode = deployMode;
    resetLiveDeployState();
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
      await finishLiveGpuStep(session, finalSnap);
    } catch (err) {
      state.gpuDeployDecision = 'Failed';
      state.gpuDeployBundleError = err?.message || t('GPU 配置会话执行失败');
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
              state.gpuDeployBundleError = verifyRes.error || t('部署包校验失败');
              state.gpuDeployFailedStepIdx = curIdx;
              state.gpuDeployDecision = 'Failed';
              rerender();
              showNotice?.(tf('{0}：{1}', t('部署失败'), state.gpuDeployBundleError), 'error');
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
          showNotice?.(t('已应用'));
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

    const emptyPickerKey = `${vm.id}:${isNpuTab ? 'npu' : 'gpu'}:${ctx.isLive ? 'live' : 'demo'}`;
    if (sortedHostGpus.length === 0) {
      if (state._gpuEmptyPickerNoticeKey !== emptyPickerKey) {
        state._gpuEmptyPickerNoticeKey = emptyPickerKey;
        showNotice?.(isNpuTab ? t('未找到宿主机 NPU') : t('未找到宿主机 GPU'), 'info');
      }
    } else {
      state._gpuEmptyPickerNoticeKey = '';
    }

    const hostRowsHtml = sortedHostGpus.map((g) => {
          const alreadyAdded = g.partitionable && assignedInstanceIds.has(g.instanceId);
          const disabled = !g.partitionable || alreadyAdded;
          const sel = !disabled && selectedSet.has(g.id);
          const tagName = disabled ? 'div' : 'button';
          const rightNote = !g.partitionable
            ? `<span class="dev-picker-tag">${t('不支持分区')}</span>`
            : alreadyAdded
              ? `<span class="dev-picker-tag">${t('已添加')}</span>`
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
              ${renderGpuIconBadgeHtml(g, 38)}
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
      `<button class="winui-btn" id="gpuBackListBtn" type="button">${t('返回')}</button><div class="winui-split-btn accent ${canStartSetup ? '' : 'is-disabled'}" id="gpuStartDeploySplit"><button class="winui-split-main" id="gpuStartDeployBtn" type="button" ${disabledAttr}>${t('开始配置')}</button><span class="winui-split-sep" aria-hidden="true"></span><button class="winui-split-drop" id="gpuStartDeployMenuBtn" type="button" aria-haspopup="menu" aria-expanded="false" aria-label="${t('更多配置选项')}" ${disabledAttr}><span class="fi" style="font-size:10px;">&#xE70D;</span></button></div>`,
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
          memoryText: picked.memoryText || t('未知'),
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
      state.gpuDeployFailedStepIdx = -1;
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
      flyout.innerHTML = `<button class="winui-split-flyout-item" id="gpuAssignOnlyBtn" type="button" role="menuitem"><span class="fi" style="font-size:14px;">&#xE710;</span><span>${isNpuTab ? t('仅添加 NPU') : t('仅添加 GPU')}</span></button>`;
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

    let inlineActionsStep = '';
    let inlineActionsHtml = '';
    let inlineDecisionTargetStep = '';
    let decisionBoxHtml = '';
    let completionBoxHtml = '';

    const pendingDecision = isLiveMode
      ? (state.gpuDeployLiveSnap?.pendingDecision ?? state.gpuDeployLiveSnap?.PendingDecision ?? null)
      : null;
    const canGoBackDecision = isLiveMode
      ? Boolean(pendingDecision?.canGoBack ?? pendingDecision?.CanGoBack)
      : true;

    if (decision === 'PowerOff') {
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuDecisionCancelBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="gpuDecisionPowerOffBtn" type="button">${t('关机并继续')}</button>`,
        null
      );
    } else if (decision === 'FallbackOptions') {
      const reselectBtnHtml = canGoBackDecision
        ? `<button class="winui-btn" id="gpuDecisionReselectPartBtn" type="button">${t('重选分区')}</button>`
        : '';
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuDecisionCancelBtn" type="button">${t('返回')}</button>${reselectBtnHtml}<button class="winui-btn" id="gpuDecisionSkipDriversBtn" type="button">${t('跳过驱动')}</button>`,
        null
      );
    } else {
      ctx.setPageTabsTrailingAction?.('', null);
    }
    if (decision === 'SelectPartition') {
      inlineDecisionTargetStep = t('选择分区');
      const selectedPart =
        activePartitions.find((p) => p.id === state.gpuSelectedPartitionId) ||
        activePartitions.find(isEligibleGpuPartition) ||
        activePartitions[0] ||
        null;
      if (selectedPart && selectedPart.id !== state.gpuSelectedPartitionId) {
        state.gpuSelectedPartitionId = selectedPart.id;
      }
      const partRows =
        activePartitions.length === 0
          ? `<div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);line-height:1.45;">${t('仅支持未加密的 Windows 或 Linux 分区')}</div>`
          : activePartitions.map((p, partIdx) => {
              const sel = (selectedPart?.id || '') === p.id;
              const isUnsupportedRow = !p.locked && p.osType !== 'Windows' && p.osType !== 'Linux';
              const badgeText = p.locked ? t('需先解除 BitLocker') : isUnsupportedRow ? t('不支持') : '';
              const helpText = p.locked
                ? t('分区已加密，请开机关闭 BitLocker 后重试')
                : isUnsupportedRow
                  ? t('仅支持未加密的 Windows 或 Linux 分区')
                  : '';
              const statusTag = badgeText
                ? `<span class="dev-picker-tag-wrap" data-stop-prop><span class="dev-picker-tag">${escapeDeviceHtml(badgeText)}</span><button class="setting-info-btn" style="width:22px;height:22px;min-width:22px;min-height:22px;padding:0;" data-info-desc="${escapeDeviceHtml(helpText)}" title="${escapeDeviceHtml(helpText)}" type="button"><span class="fi" style="font-size:13.5px;">&#xE946;</span></button></span>`
                : '';
              const partNumber = p.partitionNumber ?? partIdx + 1;
              const rawDiskLabel = String(p.diskLabel || '').trim();
              const safeDiskLabel = rawDiskLabel || (p.diskPath ? formatStorageFileName(p.diskPath, '--') : '--');
              const partSubtitle = tf('{0} 分区 {1}', t(safeDiskLabel), partNumber);
              return `
                <div class="dev-picker-row ${sel ? 'is-selected' : ''}" data-gpu-part="${escapeDeviceHtml(p.id)}">
                  <span class="dev-radio"></span>
                  <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">${p.locked ? '&#xE72E;' : '&#xEDA2;'}</span>
                  <div style="min-width:0;">
                    <div style="font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${escapeDeviceHtml(t(p.title))}</div>
                    <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;white-space:nowrap;overflow:hidden;text-overflow:ellipsis;"${p.diskPath ? ` title="${escapeDeviceHtml(p.diskPath)}"` : ''}>${escapeDeviceHtml(partSubtitle)}</div>
                  </div>
                  <div style="display:flex;align-items:center;gap:8px;">
                    ${statusTag}
                    <span class="dev-status-muted">${escapeDeviceHtml(p.sizeText)}</span>
                  </div>
                </div>
              `;
            }).join('');

      const isUnsupported = !isEligibleGpuPartition(selectedPart);

      decisionBoxHtml = `
        <div class="dev-inline-decision">
          <div class="dev-picker-list">${partRows}</div>
        </div>
      `;
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="gpuDecisionPartNextBtn" type="button" ${isUnsupported ? 'disabled' : ''}>${t('继续')}</button>`,
        null
      );
    } else if (decision === 'SelectBundle') {
      inlineDecisionTargetStep = t('选择部署包');
      const bundleSource = state.gpuLinuxBundleSource || 'online';
      const localPath = String(state.gpuLinuxLocalBundlePath || '').trim();
      const hasZipExt = localPath.length > 0 && /\.zip$/i.test(localPath);
      const rawInspect = state.gpuLinuxBundleInspect;
      const inspectMatchesPath = Boolean(
        rawInspect &&
          (isLiveMode
            ? String(rawInspect.path ?? rawInspect.token ?? '').trim().toLowerCase() === localPath.toLowerCase()
            : state.gpuLinuxLocalFile
              ? true
              : String(rawInspect.path ?? rawInspect.token ?? '').trim().toLowerCase() === localPath.toLowerCase())
      );
      const inspectState = inspectMatchesPath ? rawInspect : null;
      let inspectBannerHtml = '';
      if (bundleSource === 'local') {
        if (localPath && !hasZipExt) {
          inspectBannerHtml = isLiveMode
            ? ''
            : renderStorageInlineBannerHtml({ severity: 'error', text: t('部署包文件需为 .zip 压缩包') });
        } else if (inspectState?.status === 'checking') {
          inspectBannerHtml = renderStorageInlineBannerHtml({ severity: 'info', text: t('正在校验部署包…') });
        } else if (inspectState?.status === 'error') {
          inspectBannerHtml = isLiveMode
            ? ''
            : renderStorageInlineBannerHtml({ severity: 'error', text: inspectState.error });
        } else if (inspectState?.status === 'valid') {
          const archText = inspectState.arch || 'x86_64';
          const verText = inspectState.version || '';
          const kCount = Number.isFinite(Number(inspectState.kernelCount)) ? Number(inspectState.kernelCount) : null;
          const summaryText = verText && kCount !== null
            ? tf('部署包校验通过（{0}，{1}，含 {2} 个内核模块）', archText, verText, kCount)
            : tf(
                '部署包校验通过（{0}{1}{2}）',
                archText,
                verText ? `，${verText}` : '',
                kCount !== null ? tf('，含 {0} 个内核模块', kCount) : ''
              );
          inspectBannerHtml = renderStorageInlineBannerHtml({
            severity: 'success',
            text: summaryText
          });
        }
      }
      const bundleNextDisabled =
        bundleSource === 'local' &&
        (isLiveMode
          ? !hasZipExt || !inspectState || inspectState.status !== 'valid'
          : !hasZipExt || (inspectState ? inspectState.status !== 'valid' : false));

      const sourceRowsHtml = `
        <div class="dev-picker-row ${bundleSource === 'online' ? 'is-selected' : ''}" data-gpu-bundle-src="online">
          <span class="dev-radio"></span>
          <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">&#xE753;</span>
          <div style="min-width:0;">
            <div style="display:flex;align-items:center;gap:6px;font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${t('在线获取')}</div>
            <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;">${t('自动下载最新部署包')}</div>
          </div>
        </div>
        <div class="dev-picker-row ${bundleSource === 'local' ? 'is-selected' : ''}" data-gpu-bundle-src="local">
          <span class="dev-radio"></span>
          <span class="fi" style="font-size:18px;color:var(--TextFillColorPrimaryBrush);">&#xE8B7;</span>
          <div style="min-width:0;">
            <div style="display:flex;align-items:center;gap:6px;font-size:13.5px;font-weight:600;color:var(--TextFillColorPrimaryBrush);">${t('本地文件')}</div>
            <div style="font-size:12px;color:var(--TextFillColorSecondaryBrush);margin-top:2px;">${t('选择本地 .zip 部署包')}</div>
          </div>
        </div>
      `;

      const detailHtml =
        bundleSource === 'local'
          ? `
            <div class="dev-bundle-picker-sub">
              <div class="st-input-group">
                <input type="text" class="winui-textbox is-mono" id="gpuBundleLocalPathInput" value="${escapeDeviceHtml(state.gpuLinuxLocalBundlePath || '')}" placeholder="D:\\Downloads\\linuxpv-bundle-x86_64-v0.1.1.zip" />
                <button class="winui-btn" id="gpuBundleBrowseBtn" type="button">${t('浏览')}</button>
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
        `<button class="winui-btn" id="gpuBackPartitionFromBundleBtn" type="button">${t('返回')}</button><button class="winui-btn accent" id="gpuBundleNextBtn" type="button" ${bundleNextDisabled ? 'disabled' : ''}>${t('继续')}</button>`,
        null
      );
    } else if (decision === 'CompletedLinuxMount') {
      const guestSetupCmd = isLiveMode
        ? getGuestSetupCommand(state.gpuDeployLiveSnap)
        : 'sudo mount -L GPUPV /mnt && sudo sh /mnt/setup';
      if (guestSetupCmd) {
        completionBoxHtml = `
          <div class="dev-inline-decision" style="border-color:color-mix(in srgb, var(--VmAccentBrush) 35%, transparent);margin:0 0 2px 0;">
            <div style="font-size:12.5px;color:var(--TextFillColorSecondaryBrush);">${t('启动虚拟机后，在终端运行以下命令完成驱动安装')}</div>
            <div class="dev-cmd-row">
              <div class="dev-cmd-box">
                <code class="dev-cmd-code">${escapeDeviceHtml(guestSetupCmd)}</code>
                <button class="dt-kv-head-copy" data-copy="${escapeDeviceHtml(guestSetupCmd)}" title="${t('复制命令')}" aria-label="${t('复制命令')}" type="button"><span class="fi" style="font-size:13px;">&#xE8C8;</span></button>
              </div>
            </div>
          </div>
        `;
      }
      ctx.setPageTabsTrailingAction?.(
        `<button class="winui-btn" id="gpuLinuxFinishBtn" type="button">${t('返回')}</button>`,
        null
      );
    }

    let placedDecisionCard = false;
    const isLiveStepType = (liveStep, name, numStr) => {
      const raw = String(liveStep?.type ?? '');
      return raw === name || raw === numStr;
    };
    const taskListHtml = (isLiveMode && Array.isArray(state.gpuDeployLiveSteps) && state.gpuDeployLiveSteps.length > 0
      ? state.gpuDeployLiveSteps.map((s) => s.name)
      : steps)
      .map((label, idx) => {
        const liveStep = isLiveMode && Array.isArray(state.gpuDeployLiveSteps) ? state.gpuDeployLiveSteps[idx] : null;
        const isSkipped = liveStep
          ? isLiveStepType(liveStep, 'Driver', '3') &&
            Boolean(state.gpuDeployLiveSnap?.isDriverSkipped ?? state.gpuDeployLiveSnap?.IsDriverSkipped)
          : label === driverStepLabel && decision === 'CompletedSkipped';
        const isRowError = liveStep
          ? liveStep.status === 'Failed' || liveStep.status === '3'
          : decision === 'Failed' && idx === (Number.isInteger(state.gpuDeployFailedStepIdx) && state.gpuDeployFailedStepIdx >= 0 ? state.gpuDeployFailedStepIdx : activeIdx);
        const displayLabel = liveStep ? label : t(label);
        const done = liveStep
          ? !isSkipped && (liveStep.status === 'Success' || liveStep.status === '2')
          : !isSkipped && !isRowError && (isDone || idx < activeIdx);
        const active = liveStep
          ? liveStep.status === 'Running' || liveStep.status === '1'
          : !isDone && !isRowError && idx === activeIdx;
        const isProgressStep = liveStep
          ? isLiveStepType(liveStep, 'DownloadBundle', '5') || isLiveStepType(liveStep, 'SynthesizeBundle', '6')
          : label === '下载驱动' || label === '合成驱动';
        const showStepProgress = active && isProgressStep && Number.isFinite(state.gpuDeployProgressPct);
        const stepPct = showStepProgress ? Math.max(0, Math.min(100, Math.round(state.gpuDeployProgressPct))) : 0;
        const stepPhaseLabel = liveStep
          ? liveStep.description || `${stepPct}%`
          : label === '下载驱动'
            ? `${stepPct}%`
            : state.gpuDeployProgressPhase === 'verify'
              ? tf('校验部署包 {0}%', stepPct)
              : tf('合成驱动 {0}%', stepPct);
        const iconHtml = renderDeviceStepIconHtml({ skipped: isSkipped, done, failed: isRowError, active });
        const liveStepDesc = liveStep && liveStep.description ? liveStep.description : '';
        const rowRightHtml = isSkipped
          ? `<span class="dev-status-muted">${t('已跳过')}</span>`
          : showStepProgress
            ? `<span class="dev-task-pct">${escapeDeviceHtml(stepPhaseLabel)}</span>`
            : liveStepDesc && (isRowError || active)
              ? `<span class="dev-task-pct">${escapeDeviceHtml(liveStepDesc)}</span>`
              : active && label === inlineActionsStep
                  ? inlineActionsHtml
                  : '';
        const progressBarHtml = showStepProgress
          ? `<div class="dev-task-progress"><div class="dev-task-progress-fill" style="width:${stepPct}%"></div></div>`
          : '';
        const attachDecisionHere = Boolean(
          decisionBoxHtml &&
            !placedDecisionCard &&
            (liveStep
              ? active &&
                ((isLiveStepType(liveStep, 'Driver', '3') && decision === 'SelectPartition') ||
                  (isLiveStepType(liveStep, 'SelectBundle', '4') && decision === 'SelectBundle'))
              : label === inlineDecisionTargetStep || t(label) === inlineDecisionTargetStep)
        );
        if (attachDecisionHere) placedDecisionCard = true;
        const inlineHtml = attachDecisionHere ? decisionBoxHtml : '';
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
    const fallbackDecisionHtml =
      decisionBoxHtml && !placedDecisionCard
        ? `<div class="dev-fallback-decision" id="gpuFallbackDecisionHost">${decisionBoxHtml}</div>`
        : '';

    const hasHeaderAction = Boolean(
      decision === 'PowerOff' ||
        decision === 'FallbackOptions' ||
        decision === 'SelectPartition' ||
        decision === 'SelectBundle' ||
        decision === 'CompletedLinuxMount'
    );
    if (!hasHeaderAction) {
      if (isDone) {
        ctx.setPageTabsTrailingAction?.(
          `<button class="winui-btn" id="gpuDecisionDoneBtn" type="button">${t('返回')}</button>`,
          null
        );
      } else {
        ctx.setPageTabsTrailingAction?.(
          `<button class="winui-btn" id="gpuBackListFromDeployBtn" type="button">${t('返回')}</button>`,
          null
        );
      }
    }

    host.innerHTML = `
      <div class="dev-stack">
        ${completionBoxHtml}
        <div class="dev-task-list">${taskListHtml}</div>
        ${fallbackDecisionHtml}
      </div>
    `;

    const backToList = async () => {
      clearDeployTimer();
      if (isLiveMode && state.gpuLiveSession) {
        const s = state.gpuLiveSession;
        let latestSnap = state.gpuDeployLiveSnap;
        const curState = normalizeGpuDeployState(latestSnap?.state ?? latestSnap?.State);
        try {
          if (curState === 'CleanupRequired') {
            if (typeof s.reconcile === 'function' && hasGpuAllowedAction(latestSnap, 'Reconcile', 5)) {
              latestSnap = await s.reconcile();
              mapLiveGpuSnapshot(latestSnap);
            }
            const hasExplicitActions = Array.isArray(latestSnap?.allowedActions ?? latestSnap?.AllowedActions) &&
              (latestSnap?.allowedActions ?? latestSnap?.AllowedActions).length > 0;
            if (
              typeof s.retryCleanup === 'function' &&
              (hasGpuAllowedAction(latestSnap, 'RetryCleanup', 4) ||
                (!hasExplicitActions && normalizeGpuDeployState(latestSnap?.state ?? latestSnap?.State) === 'CleanupRequired'))
            ) {
              latestSnap = await s.retryCleanup();
              mapLiveGpuSnapshot(latestSnap);
            }
            await ctx.refreshVm?.(vm.id).catch(() => {});
          } else if (!isDone && decision !== 'Failed' && decision !== 'Cancelled') {
            state._gpuSuppressCleanCancel = true;
            try {
              await s.cancel();
            } finally {
              state._gpuSuppressCleanCancel = false;
            }
          }
        } catch (err) {
          showNotice?.(err?.message || t('GPU 部署尚未完成清理'), 'error');
        }
        state.gpuLiveSession = null;
        await s.release().catch(() => {});
      }
      resetLiveDeployState();
      state.gpuMode = 'list';
      renderDashboardSummary();
      rerender();
    };
    const submitLiveDecision = async (kind, payload) => {
      const session = state.gpuLiveSession;
      const pending = state.gpuDeployLiveSnap?.pendingDecision ?? state.gpuDeployLiveSnap?.PendingDecision;
      const reqId = pending?.id ?? pending?.Id;
      if (!session || !reqId) return;
      state.gpuDeployDecision = 'Running';
      rerender();
      try {
        const nextSnap = await session.submitDecision(reqId, kind, payload);
        await finishLiveGpuStep(session, nextSnap);
      } catch (err) {
        state.gpuDeployDecision = 'Failed';
        state.gpuDeployBundleError = err?.message || t('提交 GPU 部署确认失败');
        rerender();
        showNotice?.(state.gpuDeployBundleError, 'error');
      }
    };
    (document.getElementById('gpuBackListFromDeployBtn') || host.querySelector('#gpuBackListFromDeployBtn'))?.addEventListener('click', () => void backToList());
    (document.getElementById('gpuDecisionCancelBtn') || host.querySelector('#gpuDecisionCancelBtn'))?.addEventListener('click', () => void backToList());
    (document.getElementById('gpuDecisionDoneBtn') || host.querySelector('#gpuDecisionDoneBtn'))?.addEventListener('click', () => void backToList());
    (document.getElementById('gpuLinuxFinishBtn') || host.querySelector('#gpuLinuxFinishBtn'))?.addEventListener('click', () => {
      void backToList();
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
    const submitLiveBackToPartitions = async () => {
      if (!state.gpuLiveSession) return;
      const pending = state.gpuDeployLiveSnap?.pendingDecision ?? state.gpuDeployLiveSnap?.PendingDecision;
      const reqId = pending?.id ?? pending?.Id;
      if (typeof state.gpuLiveSession.backToPartitions === 'function') {
        state.gpuDeployDecision = 'Running';
        rerender();
        const session = state.gpuLiveSession;
        try {
          const nextSnap = await session.backToPartitions(reqId);
          await finishLiveGpuStep(session, nextSnap);
        } catch (err) {
          state.gpuDeployDecision = 'Failed';
          state.gpuDeployBundleError = err?.message || t('返回分区选择失败');
          rerender();
          showNotice?.(state.gpuDeployBundleError, 'error');
        }
        return;
      }
      await submitLiveDecision('backToPartitions', {});
    };
    (document.getElementById('gpuDecisionReselectPartBtn') || host.querySelector('#gpuDecisionReselectPartBtn'))?.addEventListener('click', () => {
      if (isLiveMode && state.gpuLiveSession) {
        void submitLiveBackToPartitions();
        return;
      }
      clearDeployTimer();
      state.gpuDeployTargetOs = null;
      state.gpuDeployPartitionResolved = false;
      const baseSteps = getDeployStepsForMode(deployMode, null, 'online', isNpuTab);
      state.gpuDeploySimIdx = Math.max(0, baseSteps.indexOf('选择分区'));
      state.gpuDeployDecision = 'SelectPartition';
      rerender();
    });
    (document.getElementById('gpuDecisionSkipDriversBtn') || host.querySelector('#gpuDecisionSkipDriversBtn'))?.addEventListener('click', () => {
      if (isLiveMode && state.gpuLiveSession) {
        void submitLiveDecision('fallback', { action: 'SkipDriver' });
        return;
      }
      clearDeployTimer();
      state.gpuDeployDecision = 'CompletedSkipped';
      rerender();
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
    const runLiveBundleInspect = async (rawPath, { updateDomOnly = false } = {}) => {
      const trimmed = String(rawPath || '').trim();
      const seq = (state.gpuBundleInspectSeq || 0) + 1;
      state.gpuBundleInspectSeq = seq;
      const syncUi = (st) => {
        if (updateDomOnly) {
          const nextBtn = document.getElementById('gpuBundleNextBtn') || host.querySelector('#gpuBundleNextBtn');
          const inspectHost = host.querySelector('#gpuBundleInspectHost');
          const isZip = trimmed.length > 0 && /\.zip$/i.test(trimmed);
          if (nextBtn) nextBtn.disabled = !(isZip && st?.status === 'valid');
          if (inspectHost) {
            if (!trimmed || !isZip || st?.status === 'error') {
              inspectHost.innerHTML = '';
            } else if (st?.status === 'checking') {
              inspectHost.innerHTML = renderStorageInlineBannerHtml({ severity: 'info', text: t('正在校验部署包…') });
            } else if (st?.status === 'valid') {
              const archText = st.arch || 'x86_64';
              const verText = st.version || '';
              const kCount = Number.isFinite(Number(st.kernelCount)) ? Number(st.kernelCount) : null;
              const txt = verText && kCount !== null
                ? tf('部署包校验通过（{0}，{1}，含 {2} 个内核模块）', archText, verText, kCount)
                : tf(
                    '部署包校验通过（{0}{1}{2}）',
                    archText,
                    verText ? `，${verText}` : '',
                    kCount !== null ? tf('，含 {0} 个内核模块', kCount) : ''
                  );
              inspectHost.innerHTML = renderStorageInlineBannerHtml({ severity: 'success', text: txt });
            } else {
              inspectHost.innerHTML = '';
            }
          }
        } else {
          rerender();
        }
      };
      if (!trimmed) {
        state.gpuLinuxBundleInspect = null;
        syncUi(null);
        return;
      }
      if (!/\.zip$/i.test(trimmed)) {
        state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: t('部署包文件需为 .zip 压缩包') };
        syncUi(state.gpuLinuxBundleInspect);
        showNotice?.(t('部署包文件需为 .zip 压缩包'), 'error');
        return;
      }
      if (typeof ctx.serverAdapter?.inspectLinuxGpuPvBundle !== 'function') {
        state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: t('当前服务端未提供部署包校验接口') };
        syncUi(state.gpuLinuxBundleInspect);
        showNotice?.(state.gpuLinuxBundleInspect.error, 'error');
        return;
      }
      state.gpuLinuxBundleInspect = { status: 'checking', path: trimmed, token: trimmed };
      syncUi(state.gpuLinuxBundleInspect);
      try {
        const insp = await ctx.serverAdapter.inspectLinuxGpuPvBundle(trimmed);
        if (state.gpuBundleInspectSeq !== seq) return;
        if (String(state.gpuLinuxLocalBundlePath || '').trim().toLowerCase() !== trimmed.toLowerCase()) return;
        const arch = insp?.architecture ?? insp?.Architecture ?? '';
        const version = insp?.version ?? insp?.Version ?? '';
        const rawKernelCount = insp?.kernelCount ?? insp?.KernelCount;
        const kernelCount = Number.isFinite(Number(rawKernelCount)) ? Number(rawKernelCount) : undefined;
        const explicitInvalid = insp?.isValid === false || insp?.IsValid === false;
        const ok = Boolean(insp && !explicitInvalid && (insp.isValid === true || insp.IsValid === true || arch || version || kernelCount !== undefined));
        if (ok) {
          state.gpuLinuxBundleInspect = {
            status: 'valid',
            path: trimmed,
            token: trimmed,
            arch: arch || 'x86_64',
            version: version || '',
            kernelCount
          };
          syncUi(state.gpuLinuxBundleInspect);
        } else {
          const errMsg = insp?.error || insp?.Error || t('宿主机部署包校验失败');
          state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: errMsg };
          syncUi(state.gpuLinuxBundleInspect);
          showNotice?.(errMsg, 'error');
        }
      } catch (err) {
        if (state.gpuBundleInspectSeq !== seq) return;
        const errMsg = err?.message || t('宿主机部署包校验失败');
        state.gpuLinuxBundleInspect = { status: 'error', path: trimmed, token: trimmed, error: errMsg };
        syncUi(state.gpuLinuxBundleInspect);
        showNotice?.(errMsg, 'error');
      }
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
      if (isLiveMode) {
        if (nextBtn) nextBtn.disabled = true;
        if (inspectHost) inspectHost.innerHTML = '';
        if (!trimmed) return;
        state.gpuBundleInspectTimer = setTimeout(() => {
          state.gpuBundleInspectTimer = null;
          if (state.gpuMode !== 'deploy' || state.gpuDeployDecision !== 'SelectBundle') return;
          void runLiveBundleInspect(trimmed, { updateDomOnly: true });
        }, 350);
        return;
      }
      if (nextBtn) nextBtn.disabled = !valid;
      if (inspectHost) {
        inspectHost.innerHTML =
          trimmed && !valid
            ? renderStorageInlineBannerHtml({ severity: 'error', text: t('部署包文件需为 .zip 压缩包') })
            : '';
      }
    });
    host.querySelector('#gpuBundleBrowseBtn')?.addEventListener('click', () => {
      if (isLiveMode && typeof ctx.openHostFsPicker === 'function') {
        void ctx.openHostFsPicker({
          title: t('选择宿主机上的 Linux GPUPV 部署包 (.zip)'),
          mode: 'file',
          ext: '.zip',
          initialPath: state.gpuLinuxLocalBundlePath || ''
        }).then(async (picked) => {
          if (!picked) return;
          state.gpuLinuxLocalFile = null;
          state.gpuLinuxLocalBundlePath = picked;
          state.gpuDeployBundleError = '';
          if (state.gpuBundleInspectTimer) {
            clearTimeout(state.gpuBundleInspectTimer);
            state.gpuBundleInspectTimer = null;
          }
          await runLiveBundleInspect(picked, { updateDomOnly: false });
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
      if (isLiveMode && state.gpuLiveSession) {
        if (canGoBackDecision) {
          void submitLiveBackToPartitions();
        } else {
          void backToList();
        }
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
      const nextStep = source === 'online' ? t('下载驱动') : t('合成驱动');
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
      showNotice(t('已完成 Windows 驱动注入'));
      backToList();
    });

    requestAnimationFrame(() => onLayoutNeeded?.());
    return;
  }

  // =========================================================================
  // View 1: 主视图 — 极净无技术术语、聚焦显卡自身（第一行直接对齐左侧导航）
  // =========================================================================
  const openSelect = () => {
    state._gpuEmptyPickerNoticeKey = '';
    state.gpuMode = 'select';
    rerender();
  };

  ctx.setPageTabsTrailingAction?.('', null);

  const cardsHtml =
    assigns.length === 0
      ? renderAddGpuRowCardHtml(true, isNpuTab)
      : assigns
          .map((g, idx) => {
            const expanded = g.expanded === true;
            const { hasRecordedGuest, hostDriver, hasDriverUpdate, driverText, copyValue } = resolveGpuDriverDisplay(
              g,
              HOST_GPUS,
              effectiveDriverMismatch,
              ctx.isLive
            );
            const memInfo = resolveDeviceMemoryDisplay(g);
            const kvItems = [
              renderTitleFirstKvItemHtml({ title: t('芯片厂商'), stateText: resolveManu(g), copyVal: resolveManu(g) }),
              renderTitleFirstKvItemHtml({ title: t('板卡厂商'), stateText: resolveVendor(g), copyVal: resolveVendor(g) }),
              renderTitleFirstKvItemHtml({ title: t('驱动版本'), stateText: driverText, copyVal: copyValue }),
              renderTitleFirstKvItemHtml({ title: memInfo.title, stateText: memInfo.value, copyVal: memInfo.copy }),
              renderTitleFirstKvItemHtml({ title: t('设备实例路径'), stateText: g.instanceId || '--', copyVal: g.instanceId || '', wide: true })
            ].join('');

            return `
              <div class="dev-b-card ${expanded ? 'is-expanded' : ''}">
                <div class="dev-b-head" data-gpu-toggle="${idx}">
                  ${renderGpuIconBadgeHtml(g, 38)}
                  <div class="dev-b-identity">
                    <div class="dev-b-title">${escapeDeviceHtml(g.name)}</div>
                  </div>
                  <div class="dev-b-actions">
                    <div class="dev-b-actions-group" style="display:inline-flex;align-items:center;gap:6px;" data-stop-prop>
                      ${
                        hasDriverUpdate
                          ? `<button class="round-icon-btn" title="${hasRecordedGuest ? tf('更新驱动（宿主机新版本 {0}）', escapeDeviceHtml(hostDriver)) : tf('安装/更新驱动（宿主机版本 {0}）', escapeDeviceHtml(hostDriver))}" data-gpu-update="${idx}" type="button">${renderUpdateIconSvg(15)}<span class="round-icon-dot" aria-hidden="true"></span></button>`
                          : ''
                      }
                      <button class="round-icon-btn" title="${isNpuTab ? t('移除 NPU') : t('移除 GPU')}" data-gpu-remove="${idx}" type="button"><span class="fi fi-fluent" style="font-size:15.5px;">&#xF34D;</span></button>
                    </div>
                    <button class="dev-b-chevron" type="button" data-gpu-chevron="${idx}" aria-label="${expanded ? t('折叠') : t('展开')}" aria-expanded="${expanded ? 'true' : 'false'}"><span class="fi">${expanded ? '&#xE70E;' : '&#xE70D;'}</span></button>
                  </div>
                </div>
                ${expanded ? `<div class="dev-b-body"><div class="dt-kv-grid is-title-first is-2col">${kvItems}</div></div>` : ''}
              </div>
            `;
          })
          .join('');

  host.innerHTML = `
    <div class="dev-stack">
      <div style="display:flex;flex-direction:column;gap:10px;">
        ${assigns.length > 0 ? renderAddGpuRowCardHtml(false, isNpuTab) : ''}
        ${cardsHtml}
      </div>
    </div>
  `;

  // Event Bindings
  host.querySelectorAll('[data-stop-prop]').forEach((el) => {
    el.addEventListener('click', (e) => e.stopPropagation());
  });
  const toggleGpuCard = (idx) => {
    if (!assigns[idx]) return;
    assigns[idx].expanded = !(assigns[idx].expanded === true);
    rerender();
  };
  host.querySelectorAll('[data-gpu-chevron]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      toggleGpuCard(Number(btn.getAttribute('data-gpu-chevron')));
    });
  });
  host.querySelectorAll('[data-gpu-toggle]').forEach((hdr) => {
    hdr.addEventListener('click', (e) => {
      if (e.target?.closest?.('[data-stop-prop], [data-gpu-chevron]')) return;
      toggleGpuCard(Number(hdr.getAttribute('data-gpu-toggle')));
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
          ? (kindHostGpus.find((hg) => hg.instanceId && normalizeWowGpuKey(hg.instanceId) === targetKey) ||
             HOST_GPUS.find((hg) => hg.instanceId && normalizeWowGpuKey(hg.instanceId) === targetKey) ||
             null)
          : null;
        if (!hostGpu) {
          showNotice?.(
            t(isNpuTab ? '找不到对应的宿主机 NPU，无法确认可同步的驱动版本' : '找不到对应的宿主机 GPU，无法确认可同步的驱动版本'),
            'error'
          );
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
      state.gpuDeployFailedStepIdx = -1;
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
      const removedName = normalizeGpuDeviceTitle(removed?.name || removed?.title, isNpuTab);
      const removedMsg = isNpuTab ? tf('已移除 NPU“{0}”', removedName) : tf('已移除 GPU“{0}”', removedName);
      if (isLiveMode && removed) {
        try {
          btn.disabled = true;
          await ctx.serverAdapter.removeVmGpu(vm.id, removed);
          await ctx.refreshVm?.(vm.id);
          renderDashboardSummary();
          rerender();
          showNotice(removedMsg);
        } catch (err) {
          btn.disabled = false;
          showNotice(err?.message || tf('移除{0} 失败', isNpuTab ? ' NPU' : ' GPU'), 'error');
        }
        return;
      }
      const fullIdx = allAssigns.indexOf(removed);
      if (fullIdx >= 0) allAssigns.splice(fullIdx, 1);
      renderDashboardSummary();
      rerender();
      showNotice(removedMsg);
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}
