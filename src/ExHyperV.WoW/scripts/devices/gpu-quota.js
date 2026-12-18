import {
  bindSteppedEnergySlider,
  escapeDeviceHtml,
  getSteppedStopPos,
  renderEnergySliderTrackHtml,
  renderStorageInlineBannerHtml
} from './shared.js';
import { t, tf } from '../i18n.js';
import { isUmaSharedVram } from '../vm-conditions.js';

export const GPU_QUOTA_SLOT_ID = 'gpu-quota';
export const GPU_MEMORY_CAPABILITY = 'gpu.memory-quota';
export const GPU_COMPUTE_CAPABILITY = 'gpu.compute-quota';

const MEMORY_MIN_MIB = 512;
const SESSION_MAX_LIMIT = 256;
const MEMORY_LIMIT_STOPS = [
  512, 1024, 2048, 3072, 4096, 6144, 8192, 10240, 12288,
  16384, 20480, 24576, 32768, 49152, 65536, 98304, 131072
];

function calcQuotaInputWidthCh(str) {
  const visualLen = [...String(str || t('不限'))].reduce(
    (acc, ch) => acc + (/[\u4e00-\u9fff]/.test(ch) ? 2 : 1),
    0
  );
  return `${Math.max(2.2, visualLen + 0.7)}ch`;
}

function getRightUnlimitedStopPos(stops, val, upperRef) {
  const lastIdx = Math.max(0, stops.length - 1);
  if (val === null || val === undefined) return lastIdx;
  const lastFiniteIdx = Math.max(0, lastIdx - 1);
  const finiteStops = stops.slice(0, lastIdx);
  if (!finiteStops.length) return 0;
  if (val <= finiteStops[0]) return 0;
  if (val <= finiteStops[lastFiniteIdx]) {
    return getSteppedStopPos(finiteStops, val);
  }
  const hi = Math.max(finiteStops[lastFiniteIdx] + 1, upperRef || finiteStops[lastFiniteIdx] * 2);
  const frac = Math.max(0.05, Math.min(0.85, (val - finiteStops[lastFiniteIdx]) / Math.max(1, hi - finiteStops[lastFiniteIdx])));
  return lastFiniteIdx + frac;
}

export function stepGpuSessionLimit(current, dir) {
  if (dir > 0) {
    if (current === null || current === undefined) return 1;
    return Math.min(SESSION_MAX_LIMIT, Math.max(1, Math.round(Number(current))) + 1);
  }
  if (dir < 0) {
    if (current === null || current === undefined) return null;
    const cur = Math.round(Number(current));
    return cur <= 1 ? null : cur - 1;
  }
  return current ?? null;
}

export function resolveGpuQuotaAdapterKey(gpu) {
  const raw = String(gpu?.instanceId || gpu?.id || gpu?.key || gpu?.name || '').trim().toUpperCase();
  if (!raw) return '';
  let s = raw;
  if (s.startsWith('\\\\?\\')) s = s.slice(4);
  const brace = s.indexOf('#{') >= 0 ? s.indexOf('#{') : s.indexOf('{');
  if (brace >= 0) s = s.slice(0, brace);
  return s.replace(/#/g, '\\').replace(/^\\+|\\+$/g, '');
}

export function createDefaultGpuQuota() {
  return {
    memoryMiB: null,
    performancePercent: 100,
    maxEncodeSessions: null,
    maxDecodeSessions: null,
    status: 'none',
    previousQuotaDetected: false,
    diagnosticId: ''
  };
}

function parseNullableBoundedInt(raw, { min, max, treatZeroAsNull = false }) {
  if (raw === null || raw === undefined || raw === '') return null;
  const n = Number(raw);
  if (!Number.isFinite(n)) return null;
  const rounded = Math.round(n);
  if (treatZeroAsNull && rounded <= 0) return null;
  if (rounded < min) return min;
  return Math.min(max, rounded);
}

export function normalizeGpuQuota(raw) {
  const base = createDefaultGpuQuota();
  if (!raw || typeof raw !== 'object') return base;
  const memRaw = raw.memoryMiB ?? raw.MemoryMiB;
  const perfRaw = raw.performancePercent ?? raw.computePercent ?? raw.ComputePercent;
  const encRaw = raw.maxEncodeSessions ?? raw.MaxEncodeSessions ?? raw.maxNvencSessions ?? raw.MaxNvencSessions;
  const decRaw = raw.maxDecodeSessions ?? raw.MaxDecodeSessions;
  const perfNum = perfRaw === null || perfRaw === undefined || perfRaw === '' ? 100 : Number(perfRaw);
  return {
    memoryMiB: parseNullableBoundedInt(memRaw, { min: MEMORY_MIN_MIB, max: 1048576, treatZeroAsNull: true }),
    performancePercent: Number.isFinite(perfNum) ? Math.max(1, Math.min(100, Math.round(perfNum))) : 100,
    maxEncodeSessions: parseNullableBoundedInt(encRaw, { min: 1, max: SESSION_MAX_LIMIT, treatZeroAsNull: true }),
    maxDecodeSessions: parseNullableBoundedInt(decRaw, { min: 1, max: SESSION_MAX_LIMIT, treatZeroAsNull: true }),
    status: String(raw.status || 'none'),
    previousQuotaDetected: Boolean(raw.previousQuotaDetected),
    diagnosticId: String(raw.diagnosticId || '')
  };
}

export function hasActiveGpuQuota(quota) {
  const q = normalizeGpuQuota(quota);
  return (
    q.memoryMiB !== null ||
    q.performancePercent < 100 ||
    q.maxEncodeSessions !== null ||
    q.maxDecodeSessions !== null
  );
}

export function isGpuQuotaEqual(a, b) {
  const na = normalizeGpuQuota(a);
  const nb = normalizeGpuQuota(b);
  return (
    na.memoryMiB === nb.memoryMiB &&
    na.performancePercent === nb.performancePercent &&
    na.maxEncodeSessions === nb.maxEncodeSessions &&
    na.maxDecodeSessions === nb.maxDecodeSessions
  );
}

export function parseMemoryTextToMiB(rawText) {
  const cleaned = String(rawText || '').replace(/,/g, '').trim();
  const match = cleaned.match(/^([\d.]+)\s*(TB|TiB|GB|GiB|MB|MiB)$/i);
  if (!match) return 0;
  const num = Number.parseFloat(match[1]);
  if (!Number.isFinite(num) || num <= 0) return 0;
  const unit = match[2].toUpperCase();
  if (unit.startsWith('T')) return Math.round(num * 1024 * 1024);
  if (unit.startsWith('G')) return Math.round(num * 1024);
  return Math.round(num);
}

export function formatMiBAsGbShort(mib) {
  const gb = mib / 1024;
  if (!Number.isFinite(gb) || gb <= 0) return '0 GB';
  const rounded = mib % 1024 === 0 ? String(gb) : gb.toFixed(1).replace(/\.0$/, '');
  return `${rounded} GB`;
}

export function resolveGpuQuotaMemoryBounds(gpu, hostGpus = []) {
  const key = resolveGpuQuotaAdapterKey(gpu);
  const matchedHost = key
    ? (hostGpus || []).find((h) => resolveGpuQuotaAdapterKey(h) === key) || null
    : null;
  const source = matchedHost || gpu || {};

  const dedicatedBytes = Number(source.dedicatedMemoryBytes ?? source.vramBytes ?? source.memoryBytes ?? gpu?.dedicatedMemoryBytes ?? gpu?.memoryBytes);
  const dedicatedMiBFromBytes = Number.isFinite(dedicatedBytes) && dedicatedBytes > 0
    ? Math.round(dedicatedBytes / (1024 * 1024))
    : 0;
  const dedicatedMiBFromText = parseMemoryTextToMiB(source.memoryText || gpu?.memoryText);
  const dedicatedMiB = dedicatedMiBFromBytes || dedicatedMiBFromText;

  const sharedBytes = Number(source.sharedSystemMemoryBytes ?? source.sharedVramBytes ?? gpu?.sharedSystemMemoryBytes);
  const sharedMiBFromBytes = Number.isFinite(sharedBytes) && sharedBytes > 0
    ? Math.round(sharedBytes / (1024 * 1024))
    : 0;
  const sharedMiBFromText = parseMemoryTextToMiB(source.sharedMemoryText || gpu?.sharedMemoryText);
  const sharedMiB = sharedMiBFromBytes || sharedMiBFromText;

  const isUma = Boolean(
    source.isUma === true ||
    gpu?.isUma === true ||
    isUmaSharedVram({
      dedicatedBytes: dedicatedMiBFromBytes > 0 ? dedicatedBytes : undefined,
      dedicatedMiB
    })
  );
  const isDiscrete = !isUma && dedicatedMiB > 0;
  const totalMiB = isDiscrete ? dedicatedMiB : (sharedMiB || dedicatedMiB || 0);
  const sliderMaxMiB = Math.max(1024, totalMiB || 16384);

  const finiteStops = MEMORY_LIMIT_STOPS.filter((v) => v < sliderMaxMiB);
  if (finiteStops.length === 0) {
    finiteStops.push(MEMORY_MIN_MIB);
  }
  const stops = [...finiteStops, null];

  return {
    isDiscrete,
    isUma,
    totalMiB,
    sliderMaxMiB,
    totalLabel: totalMiB > 0 ? formatMiBAsGbShort(totalMiB) : '--',
    stops
  };
}

export function formatMemoryTooltipText(mib, bounds) {
  if (mib === null || mib === undefined) return t('不限');
  const val = Math.max(0, Math.round(Number(mib) || 0));
  if (val <= 0) return t('不限');
  const gbText = formatMiBAsGbShort(val);
  if (bounds?.isDiscrete && bounds.totalMiB > 0) {
    const pct = Math.max(1, Math.min(100, Math.round((val / bounds.totalMiB) * 100)));
    return val >= 1024
      ? tf('{0} MiB（约 {1}，占物理显存 {2}%）', val, gbText, pct)
      : tf('{0} MiB（占物理显存 {1}%）', val, pct);
  }
  return val >= 1024 ? tf('{0} MiB（约 {1}）', val, gbText) : `${val} MiB`;
}

export function inspectGpuQuotaExtension(extensions) {
  if (!extensions) return null;
  if (typeof extensions.inspectSlot === 'function') {
    return extensions.inspectSlot(GPU_QUOTA_SLOT_ID);
  }
  const visible = typeof extensions.visible === 'function' ? extensions.visible(GPU_QUOTA_SLOT_ID) : false;
  const memOk = typeof extensions.available === 'function' ? extensions.available(GPU_MEMORY_CAPABILITY) : false;
  const compOk = typeof extensions.available === 'function' ? extensions.available(GPU_COMPUTE_CAPABILITY) : false;
  const usable = Boolean(visible && (memOk || compOk));
  const msg = typeof extensions.reason === 'function' ? extensions.reason(GPU_QUOTA_SLOT_ID) : t('扩展不可用');
  return {
    slot: GPU_QUOTA_SLOT_ID,
    status: !visible ? 'hidden' : usable ? 'ready' : 'unavailable',
    visible,
    usable,
    module: null,
    authorization: usable ? 'granted' : 'unknown',
    service: usable ? 'ready' : 'offline',
    reason: usable ? '' : msg,
    canUse: (cap) => (cap === GPU_MEMORY_CAPABILITY ? memOk : cap === GPU_COMPUTE_CAPABILITY ? compOk : usable),
    reasonFor: () => (usable ? '' : msg)
  };
}

export function getSavedGpuQuota(state, vmId, gpu) {
  const key = resolveGpuQuotaAdapterKey(gpu);
  if (!state || !vmId || !key) return createDefaultGpuQuota();
  if (!state.gpuQuotasByVm) state.gpuQuotasByVm = {};
  if (!state.gpuQuotasByVm[vmId]) state.gpuQuotasByVm[vmId] = {};
  const existing = state.gpuQuotasByVm[vmId][key];
  if (existing) return normalizeGpuQuota(existing);

  if (gpu?.quota && typeof gpu.quota === 'object') {
    const seeded = normalizeGpuQuota(gpu.quota);
    state.gpuQuotasByVm[vmId][key] = seeded;
    return seeded;
  }

  // Dedicated demo fixture for testing "driver updated, previous quota could not be carried over".
  if (state.gpuQuotaDemoFixture === 'gpu-quota-update-warn' && !state._gpuQuotaUpdateWarnSeeded?.[vmId]) {
    if (!state._gpuQuotaUpdateWarnSeeded) state._gpuQuotaUpdateWarnSeeded = {};
    state._gpuQuotaUpdateWarnSeeded[vmId] = true;
    const preset = normalizeGpuQuota({
      memoryMiB: 2048,
      performancePercent: 50,
      maxEncodeSessions: 2,
      maxDecodeSessions: null,
      status: 'applied',
      previousQuotaDetected: true
    });
    state.gpuQuotasByVm[vmId][key] = preset;
    return preset;
  }

  return createDefaultGpuQuota();
}

export function setSavedGpuQuota(state, vmId, gpu, nextQuota) {
  const key = resolveGpuQuotaAdapterKey(gpu);
  if (!state || !vmId || !key) return;
  if (!state.gpuQuotasByVm) state.gpuQuotasByVm = {};
  if (!state.gpuQuotasByVm[vmId]) state.gpuQuotasByVm[vmId] = {};
  state.gpuQuotasByVm[vmId][key] = normalizeGpuQuota(nextQuota);
}

export function formatGpuQuotaListSummary(quota, slotInfo) {
  const q = normalizeGpuQuota(quota);
  if (q.status === 'skipped' && q.previousQuotaDetected) {
    return {
      text: t('原配额未延续'),
      caution: true,
      detail: t('上次更新驱动后未能延续原有 GPU 配额，请确认扩展授权后重新应用')
    };
  }
  if (q.status === 'unconfirmed') {
    return {
      text: t('授权未确认'),
      caution: true,
      detail: t('未能确认扩展授权状态，GPU 配额未应用')
    };
  }
  if (q.status === 'unknown') {
    return {
      text: t('状态待核实'),
      caution: true,
      detail: q.diagnosticId
        ? tf('上次配额操作未返回最终结果（诊断编号 {0}），请刷新核对后再试', q.diagnosticId)
        : t('上次配额操作未返回最终结果，请刷新核对后再试')
    };
  }
  if (q.status === 'failed') {
    return {
      text: t('配额应用失败'),
      caution: true,
      detail: q.diagnosticId
        ? tf('上次应用 GPU 配额失败（诊断编号 {0}）', q.diagnosticId)
        : t('上次应用 GPU 配额失败')
    };
  }

  if (hasActiveGpuQuota(q)) {
    const parts = [];
    if (q.memoryMiB !== null) parts.push(tf('显存 {0} MiB', q.memoryMiB));
    if (q.performancePercent < 100) parts.push(tf('性能 {0}%', q.performancePercent));
    if (q.maxEncodeSessions !== null) parts.push(tf('编码 {0} 路', q.maxEncodeSessions));
    if (q.maxDecodeSessions !== null) parts.push(tf('解码 {0} 路', q.maxDecodeSessions));
    return {
      text: parts.join(' / '),
      caution: false,
      detail: slotInfo && !slotInfo.usable ? slotInfo.reason : ''
    };
  }

  if (slotInfo && !slotInfo.usable) {
    const shortMap = {
      loading: t('正在读取扩展…'),
      error: t('无法读取扩展列表'),
      absent: t('未安装扩展')
    };
    const authLabel =
      slotInfo.authorization === 'denied'
        ? t('扩展未授权')
        : slotInfo.authorization === 'expired'
          ? t('授权已过期')
          : slotInfo.authorization === 'unknown'
            ? t('授权未确认')
            : t('扩展不可用');
    return {
      text: shortMap[slotInfo.status] || authLabel,
      caution: false,
      detail: slotInfo.reason
    };
  }

  return {
    text: t('不限'),
    caution: false,
    detail: ''
  };
}

export function inferQuotaVendor(gpu) {
  const raw = `${gpu?.instanceId || ''} ${gpu?.partitionPath || ''} ${gpu?.vendor || ''} ${gpu?.manu || ''} ${gpu?.name || ''}`.toUpperCase();
  if (raw.includes('VEN_10DE') || raw.includes('NVIDIA') || raw.includes('GEFORCE') || raw.includes('RTX') || raw.includes('GTX') || raw.includes('QUADRO') || raw.includes('TESLA')) return 'nvidia';
  if (raw.includes('VEN_1002') || raw.includes('AMD') || raw.includes('RADEON')) return 'amd';
  if (raw.includes('VEN_8086') || raw.includes('INTEL') || raw.includes('ARC') || raw.includes('IRIS') || raw.includes('UHD')) return 'intel';
  if (raw.includes('VEN_QCOM') || raw.includes('QUALCOMM') || raw.includes('ADRENO')) return 'qualcomm';
  return 'unknown';
}

export function resolveGpuQuotaCodecSupport(gpu) {
  const caps = gpu?.quotaCapabilities || gpu?.codecQuotaSupport || null;
  const supported = ['nvidia', 'amd', 'intel'].includes(inferQuotaVendor(gpu));
  const encodeSupported = typeof caps?.encode === 'boolean' ? caps.encode : supported;
  const decodeSupported = typeof caps?.decode === 'boolean' ? caps.decode : supported;
  return {
    encodeSupported,
    encodeReason: encodeSupported ? '' : String(caps?.encodeReason || t('当前 GPU 暂不支持配置硬件编码路数限制')),
    decodeSupported,
    decodeReason: decodeSupported ? '' : String(caps?.decodeReason || t('当前 GPU 暂不支持配置硬件解码路数限制'))
  };
}

function renderQuotaStatusBannerHtml(slotInfo, savedQuota) {
  const banners = [];
  if (savedQuota?.status === 'skipped' && savedQuota.previousQuotaDetected) {
    banners.push(renderStorageInlineBannerHtml({
      severity: 'warning',
      text: t('驱动已更新，但未能延续原有 GPU 配额。请确认扩展授权后重新应用配额。')
    }));
  } else if (savedQuota?.status === 'unconfirmed') {
    banners.push(renderStorageInlineBannerHtml({
      severity: 'warning',
      text: t('未能确认扩展授权状态，上次请求的 GPU 配额未应用')
    }));
  } else if (savedQuota?.status === 'unknown') {
    banners.push(renderStorageInlineBannerHtml({
      severity: 'warning',
      text: savedQuota.diagnosticId
        ? tf('上次配额操作未返回最终确认（诊断编号 {0}），请刷新并核对后再继续', savedQuota.diagnosticId)
        : t('上次配额操作未返回最终确认，请刷新并核对后再继续')
    }));
  }
  if (slotInfo && !slotInfo.usable && slotInfo.reason) {
    const sev = slotInfo.status === 'loading' ? 'info' : 'warning';
    banners.push(renderStorageInlineBannerHtml({
      severity: sev,
      text: slotInfo.reason
    }));
  }
  return banners.join('');
}

export function renderGpuQuotaFieldsHtml({
  prefix,
  gpu,
  hostGpus = [],
  draft,
  slotInfo,
  renderSettingLabelHtml
}) {
  const q = normalizeGpuQuota(draft);
  const bounds = resolveGpuQuotaMemoryBounds(gpu, hostGpus);
  const memAllowed = Boolean(slotInfo?.canUse?.(GPU_MEMORY_CAPABILITY));
  const perfAllowed = Boolean(slotInfo?.canUse?.(GPU_COMPUTE_CAPABILITY));
  const memReason = memAllowed ? '' : (slotInfo?.reasonFor?.(GPU_MEMORY_CAPABILITY) || slotInfo?.reason || '');
  const perfReason = perfAllowed ? '' : (slotInfo?.reasonFor?.(GPU_COMPUTE_CAPABILITY) || slotInfo?.reason || '');

  const codecSupport = resolveGpuQuotaCodecSupport(gpu);
  const advBaseAllowed = Boolean(slotInfo?.usable);
  const encDisabled = !advBaseAllowed || !codecSupport.encodeSupported;
  const decDisabled = !advBaseAllowed || !codecSupport.decodeSupported;
  const encReason = !advBaseAllowed ? (slotInfo?.reason || '') : codecSupport.encodeReason;
  const decReason = !advBaseAllowed ? (slotInfo?.reason || '') : codecSupport.decodeReason;

  const unlimitedLabel = t('不限');
  const memUnlimited = q.memoryMiB === null;
  const memStopPos = getRightUnlimitedStopPos(bounds.stops, q.memoryMiB, bounds.sliderMaxMiB);
  const memRatio = memStopPos / Math.max(1, bounds.stops.length - 1);
  const memAriaVal = memUnlimited ? bounds.stops.length - 1 : Math.min(bounds.stops.length - 2, Math.round(memStopPos));
  const memTooltip = formatMemoryTooltipText(q.memoryMiB, bounds);
  const memDispVal = memUnlimited ? '' : String(q.memoryMiB);
  const memDesc = t('限制虚拟机最多可使用的 GPU 显存容量');

  const perfUnlimited = q.performancePercent >= 100;
  const perfRatio = (q.performancePercent - 1) / 99;
  const perfTooltip = perfUnlimited ? unlimitedLabel : `${q.performancePercent}%`;
  const perfDispVal = perfUnlimited ? '' : String(q.performancePercent);
  const perfDesc = t('限制虚拟机最多可占用的 GPU 性能比例');

  const encUnlimited = q.maxEncodeSessions === null;
  const encDispVal = encUnlimited ? '' : String(q.maxEncodeSessions);

  const decUnlimited = q.maxDecodeSessions === null;
  const decDispVal = decUnlimited ? '' : String(q.maxDecodeSessions);

  const label = typeof renderSettingLabelHtml === 'function'
    ? renderSettingLabelHtml
    : (title) => `<div class="setting-label-grid"><span class="setting-label-title">${escapeDeviceHtml(title)}</span></div>`;

  return `
    <div class="isa-grid-2x2 gpu-quota-core-grid">
      <div class="energy-card compact-head-mode ${memAllowed ? '' : 'is-disabled'}" data-gpu-quota-card="memory">
        <div class="energy-card-head">
          ${label(t('显存限制'), memDesc, memReason)}
          <div class="energy-val-group">
            <div class="energy-val-inline">
              <input
                type="text"
                inputmode="numeric"
                class="energy-num-input compact-num ${memUnlimited ? 'is-unlimited' : ''}"
                id="${prefix}-mem-input"
                value="${memDispVal}"
                placeholder="${escapeDeviceHtml(unlimitedLabel)}"
                style="width:${calcQuotaInputWidthCh(memDispVal || unlimitedLabel)};max-width:none;"
                aria-label="${t('显存限制')}"
                ${memAllowed ? '' : 'disabled'}
              />
              <span class="energy-num-unit" id="${prefix}-mem-unit" style="${memUnlimited ? 'display:none;' : ''}">MiB</span>
            </div>
          </div>
        </div>
        ${renderEnergySliderTrackHtml({
          id: `${prefix}-mem-slider`,
          min: 0,
          max: bounds.stops.length - 1,
          value: memAriaVal,
          ratio: memRatio,
          tooltipText: memTooltip,
          tooltipId: `${prefix}-mem-tooltip`,
          disabled: !memAllowed
        })}
      </div>

      <div class="energy-card compact-head-mode ${perfAllowed ? '' : 'is-disabled'}" data-gpu-quota-card="performance">
        <div class="energy-card-head">
          ${label(t('性能限制'), perfDesc, perfReason)}
          <div class="energy-val-group">
            <div class="energy-val-inline">
              <input
                type="text"
                inputmode="numeric"
                class="energy-num-input compact-num ${perfUnlimited ? 'is-unlimited' : ''}"
                id="${prefix}-perf-input"
                value="${perfDispVal}"
                placeholder="${escapeDeviceHtml(unlimitedLabel)}"
                style="width:${calcQuotaInputWidthCh(perfDispVal || unlimitedLabel)};max-width:none;"
                aria-label="${t('性能限制')}"
                ${perfAllowed ? '' : 'disabled'}
              />
              <span class="energy-num-unit" id="${prefix}-perf-unit" style="${perfUnlimited ? 'display:none;' : ''}">%</span>
            </div>
          </div>
        </div>
        ${renderEnergySliderTrackHtml({
          id: `${prefix}-perf-slider`,
          min: 1,
          max: 100,
          value: q.performancePercent,
          ratio: perfRatio,
          tooltipText: perfTooltip,
          tooltipId: `${prefix}-perf-tooltip`,
          disabled: !perfAllowed
        })}
      </div>

      <div class="isa-card uniform-1row gpu-quota-stepper ${encDisabled ? 'is-disabled' : ''}" data-gpu-quota-card="encode">
        <div class="isa-card-row">
          ${label(t('最大硬件编码路数'), t('限制虚拟机同时开启的硬件视频编码路数'), encReason, codecSupport.encodeSupported ? 'action' : 'hard')}
          <div class="isa-num-box">
            <button
              type="button"
              class="isa-num-step"
              id="${prefix}-enc-dec-btn"
              data-step-dir="-1"
              title="${t('减小')}"
              aria-label="${t('减小')}"
              ${encDisabled || encUnlimited ? 'disabled' : ''}
            >
              <span class="fi" style="font-size:12px;" aria-hidden="true">&#xE738;</span>
            </button>
            <input
              type="text"
              inputmode="numeric"
              class="isa-num-input"
              id="${prefix}-enc-input"
              value="${encDispVal}"
              placeholder="${escapeDeviceHtml(unlimitedLabel)}"
              aria-label="${t('最大硬件编码路数')}"
              ${encDisabled ? 'disabled' : ''}
            />
            <button
              type="button"
              class="isa-num-step"
              id="${prefix}-enc-inc-btn"
              data-step-dir="1"
              title="${t('增大')}"
              aria-label="${t('增大')}"
              ${encDisabled || (q.maxEncodeSessions !== null && q.maxEncodeSessions >= SESSION_MAX_LIMIT) ? 'disabled' : ''}
            >
              <span class="fi" style="font-size:12px;" aria-hidden="true">&#xE710;</span>
            </button>
          </div>
        </div>
      </div>

      <div class="isa-card uniform-1row gpu-quota-stepper ${decDisabled ? 'is-disabled' : ''}" data-gpu-quota-card="decode">
        <div class="isa-card-row">
          ${label(t('最大硬件解码路数'), t('限制虚拟机同时开启的硬件视频解码路数'), decReason, codecSupport.decodeSupported ? 'action' : 'hard')}
          <div class="isa-num-box">
            <button
              type="button"
              class="isa-num-step"
              id="${prefix}-dec-dec-btn"
              data-step-dir="-1"
              title="${t('减小')}"
              aria-label="${t('减小')}"
              ${decDisabled || decUnlimited ? 'disabled' : ''}
            >
              <span class="fi" style="font-size:12px;" aria-hidden="true">&#xE738;</span>
            </button>
            <input
              type="text"
              inputmode="numeric"
              class="isa-num-input"
              id="${prefix}-dec-input"
              value="${decDispVal}"
              placeholder="${escapeDeviceHtml(unlimitedLabel)}"
              aria-label="${t('最大硬件解码路数')}"
              ${decDisabled ? 'disabled' : ''}
            />
            <button
              type="button"
              class="isa-num-step"
              id="${prefix}-dec-inc-btn"
              data-step-dir="1"
              title="${t('增大')}"
              aria-label="${t('增大')}"
              ${decDisabled || (q.maxDecodeSessions !== null && q.maxDecodeSessions >= SESSION_MAX_LIMIT) ? 'disabled' : ''}
            >
              <span class="fi" style="font-size:12px;" aria-hidden="true">&#xE710;</span>
            </button>
          </div>
        </div>
      </div>
    </div>
  `;
}

function bindContinuousSlider(slider, { min, max, onValue }) {
  if (!slider || max <= min) return;
  const thumbEl = /** @type {HTMLElement | null} */ (slider.querySelector('.winui-energy-thumb'));
  let dragging = false;
  let grabOffsetPx = 0;

  const commit = (val) => {
    const clamped = Math.max(min, Math.min(max, Math.round(val)));
    const ratio = (clamped - min) / (max - min);
    slider.style.setProperty('--energy-ratio', ratio.toFixed(4));
    slider.setAttribute('aria-valuenow', String(clamped));
    onValue?.(clamped);
  };

  const updateFromClientX = (clientX) => {
    const rect = slider.getBoundingClientRect();
    const thumbW = thumbEl ? thumbEl.offsetWidth : 14;
    const usableW = Math.max(1, rect.width - thumbW);
    const x = clientX - rect.left - grabOffsetPx;
    const r = Math.max(0, Math.min(1, x / usableW));
    commit(min + r * (max - min));
  };

  slider.addEventListener('pointerdown', (e) => {
    if (e.button !== 0 || slider.classList.contains('is-disabled')) return;
    e.preventDefault();
    slider.focus({ preventScroll: true });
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
    const cur = Math.round(Number(slider.getAttribute('aria-valuenow')) || min);
    const step = e.shiftKey ? 5 : 1;
    if (e.key === 'ArrowLeft' || e.key === 'ArrowDown') {
      e.preventDefault();
      commit(cur - step);
    } else if (e.key === 'ArrowRight' || e.key === 'ArrowUp') {
      e.preventDefault();
      commit(cur + step);
    } else if (e.key === 'Home') {
      e.preventDefault();
      commit(min);
    } else if (e.key === 'End') {
      e.preventDefault();
      commit(max);
    }
  });
}

export function bindGpuQuotaFieldsEvents({
  root,
  prefix,
  gpu,
  hostGpus = [],
  draft,
  onChange
}) {
  const bounds = resolveGpuQuotaMemoryBounds(gpu, hostGpus);

  const memInput = /** @type {HTMLInputElement | null} */ (root.querySelector(`#${prefix}-mem-input`));
  const memUnit = /** @type {HTMLElement | null} */ (root.querySelector(`#${prefix}-mem-unit`));
  const memSlider = /** @type {HTMLElement | null} */ (root.querySelector(`#${prefix}-mem-slider`));
  const memTooltip = root.querySelector(`#${prefix}-mem-tooltip`);

  const perfInput = /** @type {HTMLInputElement | null} */ (root.querySelector(`#${prefix}-perf-input`));
  const perfUnit = /** @type {HTMLElement | null} */ (root.querySelector(`#${prefix}-perf-unit`));
  const perfSlider = /** @type {HTMLElement | null} */ (root.querySelector(`#${prefix}-perf-slider`));
  const perfTooltip = root.querySelector(`#${prefix}-perf-tooltip`);

  const encInput = /** @type {HTMLInputElement | null} */ (root.querySelector(`#${prefix}-enc-input`));
  const encDecBtn = /** @type {HTMLButtonElement | null} */ (root.querySelector(`#${prefix}-enc-dec-btn`));
  const encIncBtn = /** @type {HTMLButtonElement | null} */ (root.querySelector(`#${prefix}-enc-inc-btn`));

  const decInput = /** @type {HTMLInputElement | null} */ (root.querySelector(`#${prefix}-dec-input`));
  const decDecBtn = /** @type {HTMLButtonElement | null} */ (root.querySelector(`#${prefix}-dec-dec-btn`));
  const decIncBtn = /** @type {HTMLButtonElement | null} */ (root.querySelector(`#${prefix}-dec-inc-btn`));

  const unlimitedLabel = t('不限');

  const syncMemoryVisual = (mibRaw, updateInputText = true, enforceMin = true) => {
    const isNull = mibRaw === null || mibRaw === undefined || Number(mibRaw) <= 0;
    const val = isNull
      ? null
      : Math.min(1048576, Math.max(enforceMin ? MEMORY_MIN_MIB : 1, Math.round(Number(mibRaw))));
    draft.memoryMiB = val;
    const showUnlimited = val === null && (updateInputText || !memInput || memInput.value.trim() === '');
    if (updateInputText && memInput) {
      memInput.value = val === null ? '' : String(val);
    }
    if (memInput) {
      memInput.classList.toggle('is-unlimited', showUnlimited);
      memInput.style.width = calcQuotaInputWidthCh(showUnlimited ? unlimitedLabel : memInput.value || String(val));
    }
    if (memUnit) {
      memUnit.style.display = showUnlimited ? 'none' : '';
    }
    if (memSlider) {
      const pos = getRightUnlimitedStopPos(bounds.stops, val, bounds.sliderMaxMiB);
      const lastIdx = Math.max(1, bounds.stops.length - 1);
      const ratio = pos / lastIdx;
      const ariaVal = val === null ? lastIdx : Math.min(lastIdx - 1, Math.round(pos));
      memSlider.style.setProperty('--energy-ratio', ratio.toFixed(4));
      memSlider.setAttribute('aria-valuenow', String(ariaVal));
    }
    if (memTooltip) memTooltip.textContent = formatMemoryTooltipText(val, bounds);
    onChange?.();
  };

  if (memSlider && !memSlider.classList.contains('is-disabled')) {
    bindSteppedEnergySlider(memSlider, {
      count: bounds.stops.length,
      onStep: (idx) => syncMemoryVisual(bounds.stops[idx] ?? null, true, true)
    });
  }
  memInput?.addEventListener('input', () => {
    const raw = memInput.value.trim();
    if (raw === '') {
      syncMemoryVisual(null, false, false);
      return;
    }
    const parsed = Number.parseInt(raw, 10);
    if (!Number.isFinite(parsed) || parsed < 0) return;
    if (parsed === 0) {
      syncMemoryVisual(null, false, false);
      return;
    }
    syncMemoryVisual(parsed, false, false);
  });
  memInput?.addEventListener('blur', () => {
    syncMemoryVisual(draft.memoryMiB, true, true);
  });

  const syncPerfVisual = (pctRaw, updateInputText = true) => {
    const num = pctRaw === null || pctRaw === undefined ? 100 : Number(pctRaw);
    const val = Number.isFinite(num) ? Math.max(1, Math.min(100, Math.round(num))) : 100;
    draft.performancePercent = val;
    const isUnlimited = val >= 100;
    const showUnlimited = isUnlimited && (updateInputText || !perfInput || perfInput.value.trim() === '');
    if (updateInputText && perfInput) {
      perfInput.value = isUnlimited ? '' : String(val);
    }
    if (perfInput) {
      perfInput.classList.toggle('is-unlimited', showUnlimited);
      perfInput.style.width = calcQuotaInputWidthCh(showUnlimited ? unlimitedLabel : perfInput.value || String(val));
    }
    if (perfUnit) {
      perfUnit.style.display = showUnlimited ? 'none' : '';
    }
    if (perfSlider) {
      const ratio = (val - 1) / 99;
      perfSlider.style.setProperty('--energy-ratio', ratio.toFixed(4));
      perfSlider.setAttribute('aria-valuenow', String(val));
    }
    if (perfTooltip) perfTooltip.textContent = isUnlimited ? unlimitedLabel : `${val}%`;
    onChange?.();
  };

  if (perfSlider && !perfSlider.classList.contains('is-disabled')) {
    bindContinuousSlider(perfSlider, {
      min: 1,
      max: 100,
      onValue: (val) => syncPerfVisual(val, true)
    });
  }
  perfInput?.addEventListener('input', () => {
    const raw = perfInput.value.trim();
    if (raw === '') {
      syncPerfVisual(100, false);
      return;
    }
    const parsed = Number.parseInt(raw, 10);
    if (!Number.isFinite(parsed)) return;
    syncPerfVisual(Math.max(1, Math.min(100, parsed)), false);
  });
  perfInput?.addEventListener('blur', () => {
    syncPerfVisual(draft.performancePercent, true);
  });

  const bindSessionStepper = (field, inputEl, decBtn, incBtn) => {
    const isFieldDisabled = Boolean(inputEl?.disabled);
    const sync = (valRaw, updateText = true) => {
      const isNull = valRaw === null || valRaw === undefined || Number(valRaw) <= 0;
      const val = isNull
        ? null
        : Math.max(1, Math.min(SESSION_MAX_LIMIT, Math.round(Number(valRaw))));
      draft[field] = val;
      if (updateText && inputEl) {
        inputEl.value = val === null ? '' : String(val);
      }
      if (decBtn) decBtn.disabled = isFieldDisabled || val === null;
      if (incBtn) incBtn.disabled = isFieldDisabled || (val !== null && val >= SESSION_MAX_LIMIT);
      onChange?.();
    };
    decBtn?.addEventListener('click', () => {
      if (isFieldDisabled) return;
      sync(stepGpuSessionLimit(draft[field], -1), true);
    });
    incBtn?.addEventListener('click', () => {
      if (isFieldDisabled) return;
      sync(stepGpuSessionLimit(draft[field], 1), true);
    });
    inputEl?.addEventListener('input', () => {
      const raw = inputEl.value.trim();
      if (raw === '') {
        sync(null, false);
        return;
      }
      const parsed = Number.parseInt(raw, 10);
      if (!Number.isFinite(parsed) || parsed < 0) return;
      sync(parsed, false);
    });
    inputEl?.addEventListener('keydown', (e) => {
      if (isFieldDisabled) return;
      if (e.key === 'ArrowUp') {
        e.preventDefault();
        sync(stepGpuSessionLimit(draft[field], 1), true);
      } else if (e.key === 'ArrowDown') {
        e.preventDefault();
        sync(stepGpuSessionLimit(draft[field], -1), true);
      }
    });
    inputEl?.addEventListener('blur', () => sync(draft[field], true));
  };

  bindSessionStepper('maxEncodeSessions', encInput, encDecBtn, encIncBtn);
  bindSessionStepper('maxDecodeSessions', decInput, decDecBtn, decIncBtn);
}

export function renderGpuQuotaSubpage({
  host,
  ctx,
  state,
  vm,
  assigns,
  HOST_GPUS,
  renderGpuIconBadgeHtml,
  renderSettingLabelHtml,
  rerender,
  onStartQuotaTask,
  onLayoutNeeded
}) {
  const slotInfo = inspectGpuQuotaExtension(ctx.extensions);
  if (!slotInfo || !slotInfo.visible) {
    state.gpuMode = 'list';
    rerender();
    return;
  }

  const targetKey = state.gpuQuotaTargetKey || '';
  const targetGpu =
    assigns.find((g) => resolveGpuQuotaAdapterKey(g) === targetKey) ||
    assigns[0] ||
    null;

  if (!targetGpu) {
    state.gpuMode = 'list';
    rerender();
    return;
  }

  const adapterKey = resolveGpuQuotaAdapterKey(targetGpu);
  const saved = getSavedGpuQuota(state, vm.id, targetGpu);
  if (
    !state.gpuQuotaDraft ||
    state.gpuQuotaDraftVmId !== vm.id ||
    state.gpuQuotaDraftAdapterKey !== adapterKey
  ) {
    state.gpuQuotaDraft = normalizeGpuQuota(saved);
    state.gpuQuotaDraftVmId = vm.id;
    state.gpuQuotaDraftAdapterKey = adapterKey;
  }
  const draft = state.gpuQuotaDraft;
  const hasSavedActive = hasActiveGpuQuota(saved) || saved.previousQuotaDetected || ['applied', 'skipped', 'unconfirmed', 'unknown'].includes(saved.status);

  const computeCanApply = () => {
    if (!slotInfo.usable) return false;
    if (!isGpuQuotaEqual(saved, draft)) return true;
    return hasActiveGpuQuota(draft) && saved.status !== 'applied';
  };

  const updateHeaderActionStates = () => {
    const applyBtn = /** @type {HTMLButtonElement | null} */ (document.getElementById('gpuQuotaApplyBtn'));
    if (applyBtn) {
      applyBtn.disabled = !computeCanApply();
    }
  };

  const removeBtnHtml = hasSavedActive
    ? `<button class="winui-btn" id="gpuQuotaRemoveBtn" type="button">${t('移除配额')}</button>`
    : '';
  ctx.setPageTabsTrailingAction?.(
    `<button class="winui-btn" id="gpuQuotaBackBtn" type="button">${t('返回')}</button>${removeBtnHtml}<button class="winui-btn accent" id="gpuQuotaApplyBtn" type="button" ${computeCanApply() ? '' : 'disabled'}>${t('应用')}</button>`,
    null
  );

  const statusBannerHtml = renderQuotaStatusBannerHtml(slotInfo, saved);

  host.innerHTML = `
    <div class="dev-stack gpu-quota-subpage">
      <div class="dev-b-card gpu-quota-head-card">
        <div class="dev-b-head is-static">
          ${renderGpuIconBadgeHtml(targetGpu, 38)}
          <div class="dev-b-identity">
            <div class="dev-b-title">${escapeDeviceHtml(targetGpu.name)}</div>
          </div>
        </div>
      </div>

      ${statusBannerHtml}

      ${renderGpuQuotaFieldsHtml({
        prefix: 'gpuQuotaSub',
        gpu: targetGpu,
        hostGpus: HOST_GPUS,
        draft,
        slotInfo,
        renderSettingLabelHtml
      })}
    </div>
  `;

  bindGpuQuotaFieldsEvents({
    root: host,
    prefix: 'gpuQuotaSub',
    gpu: targetGpu,
    hostGpus: HOST_GPUS,
    draft,
    onChange: updateHeaderActionStates
  });

  document.getElementById('gpuQuotaBackBtn')?.addEventListener('click', () => {
    state.gpuQuotaDraft = null;
    state.gpuQuotaDraftAdapterKey = '';
    state.gpuMode = 'list';
    rerender();
  });

  document.getElementById('gpuQuotaApplyBtn')?.addEventListener('click', () => {
    if (!computeCanApply()) return;
    const nextQuota = normalizeGpuQuota(draft);
    const mode = hasActiveGpuQuota(nextQuota) ? 'apply-quota' : 'remove-quota';
    onStartQuotaTask?.({
      mode,
      targetGpus: [targetGpu],
      quotasByKey: { [adapterKey]: nextQuota }
    });
  });

  document.getElementById('gpuQuotaRemoveBtn')?.addEventListener('click', () => {
    onStartQuotaTask?.({
      mode: 'remove-quota',
      targetGpus: [targetGpu],
      quotasByKey: { [adapterKey]: createDefaultGpuQuota() }
    });
  });

  requestAnimationFrame(() => onLayoutNeeded?.());
}

export function ensureSelectionQuotaDraft(state, vmId, gpu) {
  const key = resolveGpuQuotaAdapterKey(gpu);
  if (!state.gpuSelectQuotaDraftsByVm) state.gpuSelectQuotaDraftsByVm = {};
  if (!state.gpuSelectQuotaDraftsByVm[vmId]) state.gpuSelectQuotaDraftsByVm[vmId] = {};
  if (!state.gpuSelectQuotaDraftsByVm[vmId][key]) {
    state.gpuSelectQuotaDraftsByVm[vmId][key] = createDefaultGpuQuota();
  }
  return state.gpuSelectQuotaDraftsByVm[vmId][key];
}

export function formatCompactGpuQuotaBadge(quota) {
  const q = normalizeGpuQuota(quota);
  if (!hasActiveGpuQuota(q)) return '';
  const parts = [];
  if (q.memoryMiB !== null) parts.push(`${q.memoryMiB} MiB`);
  if (q.performancePercent < 100) parts.push(`${q.performancePercent}%`);
  if (q.maxEncodeSessions !== null) parts.push(tf('编码 {0} 路', q.maxEncodeSessions));
  if (q.maxDecodeSessions !== null) parts.push(tf('解码 {0} 路', q.maxDecodeSessions));
  return parts.join(' / ');
}

export function renderGpuPickerRowQuotaActionHtml({ state, vm, gpu, slotInfo, expanded = false }) {
  if (!slotInfo || !slotInfo.visible) return '';
  const key = resolveGpuQuotaAdapterKey(gpu);
  if (!slotInfo.usable) {
    const note = slotInfo.status === 'absent'
      ? t('需要安装扩展')
      : tf('{0}，本次将仅部署常规驱动', slotInfo.reason || t('扩展不可用'));
    return `
      <button
        type="button"
        class="gpu-picker-quota-btn is-disabled"
        aria-disabled="true"
        data-stop-prop
        data-info-desc="${escapeDeviceHtml(note)}"
        title="${escapeDeviceHtml(note)}"
        aria-label="${escapeDeviceHtml(note)}"
      >
        <span class="fi" style="font-size:14px;" aria-hidden="true">&#xE9E9;</span>
      </button>
    `;
  }
  const draft = ensureSelectionQuotaDraft(state, vm.id, gpu);
  const configured = hasActiveGpuQuota(draft);
  const badgeText = formatCompactGpuQuotaBadge(draft);
  const btnTitle = badgeText ? `${t('GPU 配额')} (${badgeText})` : t('GPU 配额');
  return `
    <button
      type="button"
      class="gpu-picker-quota-btn ${configured ? 'is-configured' : ''} ${expanded ? 'is-open' : ''}"
      data-stop-prop
      data-gpu-picker-quota-toggle="${escapeDeviceHtml(key)}"
      aria-expanded="${expanded ? 'true' : 'false'}"
      title="${escapeDeviceHtml(btnTitle)}"
      aria-label="${escapeDeviceHtml(btnTitle)}"
    >
      <span class="fi" style="font-size:14px;" aria-hidden="true">&#xE9E9;</span>
      <span class="gpu-picker-quota-val" data-gpu-picker-quota-label="${escapeDeviceHtml(key)}"${badgeText ? '' : ' hidden'}>${escapeDeviceHtml(badgeText)}</span>
      <span class="fi gpu-picker-quota-chev" aria-hidden="true">${expanded ? '&#xE70E;' : '&#xE70D;'}</span>
    </button>
  `;
}

export function renderGpuPickerRowQuotaDrawerHtml({
  state,
  vm,
  gpu,
  hostGpus = [],
  slotInfo,
  renderSettingLabelHtml
}) {
  if (!slotInfo || !slotInfo.visible || !slotInfo.usable) return '';
  const key = resolveGpuQuotaAdapterKey(gpu);
  const safePrefix = `gpuPickQ-${key.replace(/[^A-Za-z0-9_-]/g, '_')}`;
  const draft = ensureSelectionQuotaDraft(state, vm.id, gpu);
  return `
    <div class="gpu-picker-quota-drawer" data-gpu-picker-quota-drawer="${escapeDeviceHtml(key)}">
      ${renderGpuQuotaFieldsHtml({
        prefix: safePrefix,
        gpu,
        hostGpus,
        draft,
        slotInfo,
        renderSettingLabelHtml
      })}
    </div>
  `;
}

export function bindGpuPickerQuotaEvents({
  host,
  state,
  vm,
  selectedGpus = [],
  selectableGpus = [],
  hostGpus = [],
  slotInfo,
  rerender
}) {
  if (!slotInfo || !slotInfo.visible || !slotInfo.usable) return;

  const lookupPool = selectableGpus.length > 0 ? selectableGpus : selectedGpus;
  host.querySelectorAll('[data-gpu-picker-quota-toggle]').forEach((btn) => {
    btn.addEventListener('click', (e) => {
      e.stopPropagation();
      const key = btn.getAttribute('data-gpu-picker-quota-toggle') || '';
      if (!key) return;
      const opening = state.gpuSelectQuotaActiveKey !== key;
      if (opening) {
        const matched = lookupPool.find((g) => resolveGpuQuotaAdapterKey(g) === key);
        if (matched?.id) {
          if (!Array.isArray(state.selectedHostGpuIds)) state.selectedHostGpuIds = [];
          if (!state.selectedHostGpuIds.includes(matched.id)) {
            state.selectedHostGpuIds = [...state.selectedHostGpuIds, matched.id];
            state.selectedHostGpuId = state.selectedHostGpuIds[0] || '';
          }
        }
      }
      state.gpuSelectQuotaActiveKey = opening ? key : '';
      rerender();
    });
  });

  if (selectedGpus.length === 0) return;

  const activeKey = state.gpuSelectQuotaActiveKey || '';
  if (!activeKey) return;
  const activeGpu = selectedGpus.find((g) => resolveGpuQuotaAdapterKey(g) === activeKey);
  if (!activeGpu) return;
  const drawerEl = Array.from(host.querySelectorAll('[data-gpu-picker-quota-drawer]'))
    .find((el) => el.getAttribute('data-gpu-picker-quota-drawer') === activeKey) || host;
  const safePrefix = `gpuPickQ-${activeKey.replace(/[^A-Za-z0-9_-]/g, '_')}`;
  const draft = ensureSelectionQuotaDraft(state, vm.id, activeGpu);

  bindGpuQuotaFieldsEvents({
    root: drawerEl,
    prefix: safePrefix,
    gpu: activeGpu,
    hostGpus,
    draft,
    onChange: () => {
      const labelEl = /** @type {HTMLElement | null} */ (
        Array.from(host.querySelectorAll('[data-gpu-picker-quota-label]'))
          .find((el) => el.getAttribute('data-gpu-picker-quota-label') === activeKey)
      );
      const toggleBtn = /** @type {HTMLElement | null} */ (
        Array.from(host.querySelectorAll('[data-gpu-picker-quota-toggle]'))
          .find((el) => el.getAttribute('data-gpu-picker-quota-toggle') === activeKey)
      );
      const badge = formatCompactGpuQuotaBadge(draft);
      if (labelEl) {
        labelEl.textContent = badge;
        labelEl.hidden = !badge;
      }
      if (toggleBtn) {
        const nextTitle = badge ? `${t('GPU 配额')} (${badge})` : t('GPU 配额');
        toggleBtn.classList.toggle('is-configured', hasActiveGpuQuota(draft));
        toggleBtn.setAttribute('title', nextTitle);
        toggleBtn.setAttribute('aria-label', nextTitle);
      }
    }
  });
}
