export function formatTimespanText(raw) {
  if (!raw) return '00:00:00';
  if (typeof raw === 'string') {
    const match = raw.trim().match(/^(?:(\d+)\.)?(\d{1,2}):(\d{2}):(\d{2})/);
    if (match) {
      const days = Number(match[1] || 0);
      const hours = days * 24 + Number(match[2] || 0);
      return `${String(hours).padStart(2, '0')}:${match[3]}:${match[4]}`;
    }
    return raw.split('.')[0] || '00:00:00';
  }
  return '00:00:00';
}
const BYTES_PER_GIB = 1024 ** 3;

function formatTrimmedDecimals(val, maxDecimals = 2) {
  return Number(val.toFixed(maxDecimals)).toString();
}

export function formatBytesCompact(bytes, { binary = false, maxDecimals = 2 } = {}) {
  const units = binary ? ['B', 'KiB', 'MiB', 'GiB', 'TiB'] : ['B', 'KB', 'MB', 'GB', 'TB'];
  const val = Number(bytes);
  if (!Number.isFinite(val) || val <= 0) return `0 ${units[0]}`;
  let unit = 0;
  let cur = val;
  while (cur >= 1024 && unit < units.length - 1) {
    cur /= 1024;
    unit++;
  }
  if (unit === 0) return `${Math.max(1, Math.round(cur))} ${units[0]}`;
  const clamped = Math.max(0, Math.min(2, Number(maxDecimals) || 0));
  return `${formatTrimmedDecimals(cur, clamped)} ${units[unit]}`;
}

export function formatBytesBinary(bytes, maxDecimals = 2) {
  return formatBytesCompact(bytes, { binary: true, maxDecimals });
}

export function formatRateBytes(bytesPerSec) {
  const val = Number(bytesPerSec);
  if (!Number.isFinite(val) || val <= 0) return '0 B/s';
  const units = ['B', 'KB', 'MB', 'GB', 'TB'];
  let unit = 0;
  let cur = val;
  while (cur >= 1024 && unit < units.length - 1) {
    cur /= 1024;
    unit++;
  }
  if (unit === 0 && cur < 1) {
    return `${formatTrimmedDecimals(Math.max(0.01, cur), 2)} B/s`;
  }
  return `${formatTrimmedDecimals(cur, 2)} ${units[unit]}/s`;
}

export function formatBitRate(bytesPerSec) {
  const bits = Number(bytesPerSec || 0) * 8;
  if (!Number.isFinite(bits) || bits <= 0) return '0 Kbps';
  if (bits >= 1e9) return `${(bits / 1e9).toFixed(2)} Gbps`;
  if (bits >= 1e6) return `${(bits / 1e6).toFixed(1)} Mbps`;
  if (bits >= 1e3) return `${Math.round(bits / 1e3)} Kbps`;
  return `${Math.max(1, Math.round(bits))} bps`;
}

function toNullableBool(value) {
  return typeof value === 'boolean' ? value : null;
}

function toNullableNumber(value) {
  if (value === null || value === undefined || value === '') return null;
  const n = Number(value);
  return Number.isFinite(n) ? n : null;
}

function toNullablePercent(value) {
  if (typeof value !== 'number' || !Number.isFinite(value)) return null;
  return Number(Math.max(0, value).toFixed(1));
}

function pushSeries(arr, val, maxLen = 60) {
  const list = Array.isArray(arr) ? arr.slice(-(maxLen - 1)) : [];
  const n = Number(val);
  list.push(Number.isFinite(n) ? Math.max(0, Math.min(100, n)) : 0);
  return list;
}

export { toNullableNumber, BYTES_PER_GIB, toNullableBool, pushSeries, toNullablePercent };
