const SURVIVALCRAFT_KEY = 'survivalcraft-api.wow';
const LINUX_GPUPV_PREFIX = '/packages/linux-gpupv/';
const LINUX_GPUPV_R2_PREFIX = 'linux-gpupv';
const LINUX_GPUPV_UPSTREAM_BASE = 'https://github.com/Justsenger/hyperv-linux-gpupv/releases';
const LINUX_GPUPV_CANONICAL_ORIGIN = 'https://api.exhyperv.com';
const PUBLIC_SITE_ORIGIN = 'https://exhyperv.com';
const DEMO_SITE_HOST = 'demo.exhyperv.com';
const API_SITE_HOST = 'api.exhyperv.com';
const CHECK_SITE_HOST = 'check.exhyperv.com';
const ALLOWED_API_ORIGINS = new Set([
  'https://exhyperv.com',
  'https://www.exhyperv.com',
  'https://demo.exhyperv.com',
]);
const LINUX_GPUPV_SUMS_TTL_SEC = 300;
const LINUX_GPUPV_MAX_SUMS_BYTES = 65536;
const LINUX_GPUPV_MAX_BUFFER_BYTES = 32 * 1024 * 1024;
const RE_LINUX_GPUPV_ASSET = /^linuxpv-bundle-(x86_64|aarch64)-([A-Za-z0-9][A-Za-z0-9._-]{0,63})\.zip$/;
const RE_SHA256_SUM_LINE = /^([0-9a-fA-F]{64})\s+\*?([^\r\n]+)$/;
const SNAPSHOT_PREFIX = 'gpu-compat/v5';
const SNAPSHOT_INDEX_KEY = `${SNAPSHOT_PREFIX}/index.json`;
const MAX_REPORT_BYTES = 16384;
const EPOCH_SECONDS = 30 * 86400;
const DAILY_WRITE_BUDGET = 60000;
const DAILY_NEW_IDENTITY_BUDGET = 120;
const MAX_OBS_PER_SOURCE_HOUR = 120;
const MAX_NEW_MODELS_PER_SOURCE_HOUR = 6;
const INDEX_FULL_REBUILD_THROTTLE_MS = 60_000;

const BLACKLISTED_VENDOR_IDS = new Set(['1414', '1234', '15AD', '80EE', '1AF4', '1AB8']);
const BLACKLISTED_MODEL_RE = /microsoft basic|microsoft virtual render driver|hyper-v|remote display|warp|vmware|virtualbox|qxl|paravirtual|virtual display|parsec|nimue/i;
const URL_LIKE_RE = /https?:\/\/|www\.|\.(com|cn|net|org|io|top|xyz)\b/i;

const KNOWN_VENDORS = new Set([
  'NVIDIA',
  'AMD',
  'Intel',
  'Qualcomm',
  'Moore Threads',
  'Lisuan',
  'Glenfly',
  'Zhaoxin',
  'Innosilicon',
  'Matrox',
]);
const VENDOR_BY_ID = new Map([
  ['10DE', 'NVIDIA'],
  ['1002', 'AMD'],
  ['8086', 'Intel'],
  ['4D4F4351', 'Qualcomm'],
  ['5143', 'Qualcomm'],
  ['1ED5', 'Moore Threads'],
  ['6766', 'Glenfly'],
  ['1D17', 'Zhaoxin'],
  ['1F49', 'Innosilicon'],
  ['102B', 'Matrox'],
]);

const DECODE_ORDER = ['H.264', 'HEVC', 'HEVC-10bit', 'VP9', 'VP9-10bit', 'AV1', 'AV1-Profile1'];
const ENCODE_ORDER = ['H.264', 'HEVC', 'VP9', 'AV1'];
const COMPUTE_ORDER = ['CUDA', 'OpenCL', 'DirectML'];

const RE_HEX_ID = /^[0-9A-F]{4,8}$/;
const RE_EVENT_ID = /^[A-Za-z0-9_-]{8,64}$/;
const RE_MODEL = /^[A-Za-z0-9 ()\[\]\-._/+:]{3,96}$/;
const RE_PRESENT = /^[A-Za-z0-9 ()\[\]\-._/+:]{1,100}$/;
const RE_VENDOR = /^[A-Za-z0-9 ._-]{2,48}$/;
const RE_OS_BUILD = /^(\d{5})(?:\.(\d{1,5}))?$/;
const RE_DRIVER = /^\d{1,4}(?:\.\d{1,5}){1,3}$/;
const RE_WDDM = /^[1-4]\.[0-9]$/;
const RE_DX = /^(?:(?:12_[0-2]|11_[0-1]|10_[0-1])\s*\/\s*(?:11_[0-1]|10_[0-1])|DX12\s+(?:12_[0-2]|11_[0-1])|DX11\s+(?:11_[0-1]|10_[0-1]))$/;
const RE_OPENGL = /^[1-4]\.\d{1,2}(?:\.\d{1,2})?$/;
const RE_VULKAN = /^1\.[0-9]\.\d{1,4}$/;
const RE_SAFE_GPU_ID = /^[a-z0-9][a-z0-9-]{2,80}$/;

function opaqueAccepted() {
  return jsonResponse({ status: 'accepted' }, 202, { 'Cache-Control': 'no-store' });
}

function jsonResponse(body, status = 200, extraHeaders = {}) {
  return new Response(JSON.stringify(body), {
    status,
    headers: {
      'Content-Type': 'application/json; charset=utf-8',
      ...extraHeaders,
    },
  });
}

function toHex(buffer) {
  return Array.from(new Uint8Array(buffer), (b) => b.toString(16).padStart(2, '0')).join('');
}

async function sha256Hex(text) {
  return toHex(await crypto.subtle.digest('SHA-256', new TextEncoder().encode(text)));
}

async function hmacSha256Hex(secret, message) {
  const key = await crypto.subtle.importKey(
    'raw',
    new TextEncoder().encode(secret),
    { name: 'HMAC', hash: 'SHA-256' },
    false,
    ['sign'],
  );
  const sig = await crypto.subtle.sign('HMAC', key, new TextEncoder().encode(message));
  return toHex(sig);
}

function slugifyModel(vendor, model) {
  const v = String(vendor || '').trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 24);
  const m = String(model || '').trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '').slice(0, 48);
  return `wmi-${v ? `${v}-` : ''}${m || 'unknown'}`;
}

function normalizeModelComparable(model) {
  return String(model || '')
    .toLowerCase()
    .replace(/\(r\)|\(tm\)|\(c\)/g, '')
    .replace(/[^a-z0-9]+/g, ' ')
    .trim();
}

function parseIpv4Bytes(ip) {
  const parts = ip.split('.');
  if (parts.length !== 4) return null;
  const out = new Uint8Array(4);
  for (let i = 0; i < 4; i++) {
    if (!/^\d{1,3}$/.test(parts[i])) return null;
    const n = Number(parts[i]);
    if (n < 0 || n > 255) return null;
    out[i] = n;
  }
  return out;
}

function parseIpv6Bytes(raw) {
  let ip = raw.toLowerCase();
  const zoneIdx = ip.indexOf('%');
  if (zoneIdx >= 0) ip = ip.slice(0, zoneIdx);
  // Handle embedded IPv4 tail (e.g. ::ffff:192.0.2.1)
  const lastColon = ip.lastIndexOf(':');
  if (lastColon >= 0 && ip.slice(lastColon + 1).includes('.')) {
    const v4 = parseIpv4Bytes(ip.slice(lastColon + 1));
    if (!v4) return null;
    const hi = ((v4[0] << 8) | v4[1]).toString(16);
    const lo = ((v4[2] << 8) | v4[3]).toString(16);
    ip = `${ip.slice(0, lastColon + 1)}${hi}:${lo}`;
  }
  const halves = ip.split('::');
  if (halves.length > 2) return null;
  const left = halves[0] ? halves[0].split(':') : [];
  const right = halves.length === 2 && halves[1] ? halves[1].split(':') : [];
  if (halves.length === 1 && left.length !== 8) return null;
  if (halves.length === 2 && left.length + right.length >= 8) return null;
  const missing = halves.length === 2 ? 8 - left.length - right.length : 0;
  const groups = [...left, ...Array(missing).fill('0'), ...right];
  if (groups.length !== 8) return null;
  const bytes = new Uint8Array(16);
  for (let i = 0; i < 8; i++) {
    if (!/^[0-9a-f]{1,4}$/.test(groups[i])) return null;
    const val = parseInt(groups[i], 16);
    bytes[i * 2] = (val >> 8) & 0xff;
    bytes[i * 2 + 1] = val & 0xff;
  }
  return bytes;
}

function normalizeClientPrefix(rawIp) {
  const ip = String(rawIp || '').trim();
  if (!ip) return null;
  const v4 = parseIpv4Bytes(ip);
  if (v4) {
    return { family: 'v4', prefixHex: toHex(v4) }; // IPv4 /32
  }
  const v6 = parseIpv6Bytes(ip);
  if (!v6) return null;
  // Unwrap IPv4-mapped IPv6 (::ffff:0:0/96)
  let isMapped = true;
  for (let i = 0; i < 10; i++) if (v6[i] !== 0) isMapped = false;
  if (isMapped && v6[10] === 0xff && v6[11] === 0xff) {
    return { family: 'v4', prefixHex: toHex(v6.subarray(12, 16)) };
  }
  return { family: 'v6', prefixHex: toHex(v6.subarray(0, 8)) }; // IPv6 /64
}

function isLocalDevRequest(request) {
  try {
    const host = new URL(request.url).hostname.replace(/^\[|\]$/g, '').toLowerCase();
    return host === 'localhost' || host === '127.0.0.1' || host === '::1' || host.endsWith('.localhost');
  } catch {
    return false;
  }
}

function resolveVoteHmacSecret(request, env) {
  const configured = typeof env?.VOTE_HMAC_SECRET === 'string' ? env.VOTE_HMAC_SECRET.trim() : '';
  if (configured) return configured;
  if (isLocalDevRequest(request)) return 'dev-ephemeral-fallback';
  return null;
}

async function computeSourceGroup(request, voteSecret, epoch) {
  const rawIp = request.headers.get('CF-Connecting-IP') || '';
  const norm = normalizeClientPrefix(rawIp);
  const asn = Number.isFinite(Number(request.cf?.asn)) ? Math.max(0, Math.trunc(Number(request.cf.asn))) : 0;
  if (!norm) {
    return { sourceGroup: 'unknown', hasNetworkVote: false, asn };
  }
  const mac = await hmacSha256Hex(voteSecret, `vote|v5|${epoch}|${norm.family}|${norm.prefixHex}`);
  return { sourceGroup: mac.slice(0, 32), hasNetworkVote: true, asn };
}

async function readBoundedJson(request, maxBytes) {
  const contentType = request.headers.get('Content-Type') || '';
  if (!contentType.toLowerCase().includes('application/json')) {
    return { error: new Response(null, { status: 415 }) };
  }
  const clHeader = request.headers.get('Content-Length');
  if (clHeader && Number(clHeader) > maxBytes) {
    return { error: new Response(null, { status: 413 }) };
  }
  if (!request.body) {
    return { error: new Response(null, { status: 400 }) };
  }
  const reader = request.body.getReader();
  const chunks = [];
  let total = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    total += value.byteLength;
    if (total > maxBytes) {
      try { await reader.cancel(); } catch {}
      return { error: new Response(null, { status: 413 }) };
    }
    chunks.push(value);
  }
  const merged = new Uint8Array(total);
  let offset = 0;
  for (const c of chunks) {
    merged.set(c, offset);
    offset += c.byteLength;
  }
  try {
    const parsed = JSON.parse(new TextDecoder().decode(merged));
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
      return { error: new Response(null, { status: 400 }) };
    }
    return { body: parsed };
  } catch {
    return { error: new Response(null, { status: 400 }) };
  }
}

function normalizeWhitelistList(raw, allowedOrder, fieldName) {
  if (raw === undefined || raw === null) return { list: [] };
  // Accept single scalar string for PowerShell 5.1 ConvertTo-Json compatibility
  let arr;
  if (Array.isArray(raw)) {
    arr = raw;
  } else if (typeof raw === 'string') {
    arr = raw.trim() ? [raw] : [];
  } else if (typeof raw === 'object' && Object.keys(raw).length === 0) {
    // PS 5.1 occasionally serializes empty array edge cases as {}
    arr = [];
  } else {
    return { error: `Invalid ${fieldName} format` };
  }
  if (arr.length > allowedOrder.length * 2) {
    return { error: `Too many entries in ${fieldName}` };
  }
  const allowedSet = new Set(allowedOrder);
  const picked = new Set();
  for (const item of arr) {
    if (typeof item !== 'string') return { error: `Non-string entry in ${fieldName}` };
    const clean = item.trim();
    if (!clean) continue;
    if (!allowedSet.has(clean)) return { error: `Unsupported value in ${fieldName}: ${clean.slice(0, 32)}` };
    picked.add(clean);
  }
  return { list: allowedOrder.filter((k) => picked.has(k)) };
}

function parseOsBuildField(val, allowEmpty, fieldName) {
  const s = typeof val === 'string' ? val.trim() : '';
  if (!s) return allowEmpty ? { value: '' } : { error: `Missing ${fieldName}` };
  const m = s.match(RE_OS_BUILD);
  if (!m) return { error: `Invalid ${fieldName}` };
  const major = Number(m[1]);
  if (major < 10240 || major > 39999) return { error: `Out-of-range ${fieldName}` };
  return { value: s };
}

function validateAndNormalizeReport(body) {
  if (typeof body.isGpuPv !== 'boolean') return { error: 'isGpuPv must be boolean' };
  const isGpuPv = body.isGpuPv;

  if (typeof body.deviceStatus !== 'number' || !Number.isInteger(body.deviceStatus) || body.deviceStatus < 0 || body.deviceStatus > 999) {
    return { error: 'deviceStatus must be integer 0..999' };
  }
  const deviceStatus = body.deviceStatus;

  const arch = typeof body.arch === 'string' ? body.arch.trim() : '';
  if (arch !== 'X64' && arch !== 'Arm64') return { error: 'arch must be X64 or Arm64' };

  const osBuildRes = parseOsBuildField(body.osBuild, false, 'osBuild');
  if (osBuildRes.error) return osBuildRes;
  const hostBuildRes = parseOsBuildField(body.hostOsBuild, true, 'hostOsBuild');
  if (hostBuildRes.error) return hostBuildRes;
  if (!isGpuPv && hostBuildRes.value) return { error: 'hostOsBuild must be empty when isGpuPv is false' };

  const model = typeof body.model === 'string' ? body.model.trim() : '';
  if (!RE_MODEL.test(model) || URL_LIKE_RE.test(model)) return { error: 'Invalid GPU model' };
  if (BLACKLISTED_MODEL_RE.test(model)) return { error: 'Virtual or software adapter ignored', status: 422 };

  let vendor = typeof body.vendor === 'string' ? body.vendor.trim() : '';
  if (!RE_VENDOR.test(vendor) || URL_LIKE_RE.test(vendor)) return { error: 'Invalid GPU vendor' };

  let vendorId = typeof body.vendorId === 'string' ? body.vendorId.trim().toUpperCase() : '';
  let deviceId = typeof body.deviceId === 'string' ? body.deviceId.trim().toUpperCase() : '';

  if (vendorId === '1414' && deviceId === '008E' && isGpuPv) {
    vendorId = '';
    deviceId = '';
  }

  let busNamespace = 'wmi';
  if (vendorId || deviceId) {
    if (!RE_HEX_ID.test(vendorId) || !RE_HEX_ID.test(deviceId)) return { error: 'Invalid vendorId or deviceId format' };
    if (/^0+$/.test(vendorId) || /^F+$/.test(vendorId) || /^0+$/.test(deviceId) || /^F+$/.test(deviceId)) {
      return { error: 'Invalid reserved hardware ID' };
    }
    if (BLACKLISTED_VENDOR_IDS.has(vendorId)) return { error: 'Virtual or software adapter ignored', status: 422 };
    const expectedVendor = VENDOR_BY_ID.get(vendorId);
    if (expectedVendor && vendor.toLowerCase() !== expectedVendor.toLowerCase()) {
      return { error: `vendor does not match vendorId ${vendorId}` };
    }
    if (expectedVendor) vendor = expectedVendor;
    busNamespace = (vendorId.length === 4 && deviceId.length === 4) ? 'pci' : 'acpi';
  } else {
    if (deviceStatus === 0) return { error: 'Healthy GPU report must include vendorId and deviceId' };
    if (!KNOWN_VENDORS.has(vendor)) return { error: 'Unknown vendor on ID-less error report' };
  }

  const gpuId = busNamespace === 'wmi'
    ? slugifyModel(vendor, model)
    : `${busNamespace}-${vendorId.toLowerCase()}-${deviceId.toLowerCase()}`;

  const presentAdapter = typeof body.presentAdapter === 'string' && body.presentAdapter.trim()
    ? body.presentAdapter.trim()
    : 'Headless';
  if (!RE_PRESENT.test(presentAdapter) || URL_LIKE_RE.test(presentAdapter)) return { error: 'Invalid presentAdapter' };

  const driverVersion = typeof body.driverVersion === 'string' ? body.driverVersion.trim() : '';
  if (driverVersion && !RE_DRIVER.test(driverVersion)) return { error: 'Invalid driverVersion' };

  const wddm = typeof body.wddm === 'string' ? body.wddm.trim() : '';
  if (wddm && !RE_WDDM.test(wddm)) return { error: 'Invalid wddm' };

  const probeVersion = Number.isInteger(Number(body.probeVersion)) && Number(body.probeVersion) >= 1 && Number(body.probeVersion) <= 99
    ? Number(body.probeVersion)
    : 4;

  let eventId = '';
  if (body.eventId !== undefined && body.eventId !== null && String(body.eventId).trim() !== '') {
    const ev = String(body.eventId).trim();
    if (!RE_EVENT_ID.test(ev)) return { error: 'Invalid eventId' };
    eventId = ev;
  }

  const cap = body.capabilities;
  if (!cap || typeof cap !== 'object' || Array.isArray(cap)) return { error: 'Missing capabilities object' };

  const isErrorCard = deviceStatus !== 0;

  // DirectX
  let directx = '无';
  const dxState = typeof cap.directx?.state === 'string' ? cap.directx.state.trim() : '';
  const dxSum = typeof cap.directx?.summary === 'string' ? cap.directx.summary.trim() : '';
  if (dxState === 'not_tested' || (isErrorCard && !dxSum)) {
    directx = '—';
  } else if (dxSum) {
    if (!RE_DX.test(dxSum)) return { error: 'Invalid directx summary' };
    directx = dxSum;
  }

  // OpenGL
  let opengl = '无';
  const glState = typeof cap.opengl?.state === 'string' ? cap.opengl.state.trim() : '';
  const glVer = typeof cap.opengl?.version === 'string' ? cap.opengl.version.trim() : '';
  if (glState === 'unknown' || glState === 'not_tested' || (isErrorCard && !glVer)) {
    opengl = '—';
  } else if (cap.opengl?.supported === true) {
    if (!RE_OPENGL.test(glVer)) return { error: 'Invalid opengl version' };
    opengl = glVer;
  }

  // Vulkan
  let vulkan = '无';
  const vkState = typeof cap.vulkan?.state === 'string' ? cap.vulkan.state.trim() : '';
  const vkVer = typeof cap.vulkan?.apiVersion === 'string' ? cap.vulkan.apiVersion.trim() : '';
  if (vkState === 'not_tested' || (isErrorCard && !vkVer)) {
    vulkan = '—';
  } else if (cap.vulkan?.supported === true) {
    if (!RE_VULKAN.test(vkVer)) return { error: 'Invalid vulkan apiVersion' };
    vulkan = vkVer;
  }

  // Decode / Encode / Compute
  const decState = typeof cap.decode?.state === 'string' ? cap.decode.state.trim() : '';
  const encState = typeof cap.encode?.state === 'string' ? cap.encode.state.trim() : '';
  const compState = typeof cap.compute?.state === 'string' ? cap.compute.state.trim() : '';

  const decRes = normalizeWhitelistList(cap.decode?.codecs, DECODE_ORDER, 'decode.codecs');
  if (decRes.error) return decRes;
  const encRes = normalizeWhitelistList(cap.encode?.codecs, ENCODE_ORDER, 'encode.codecs');
  if (encRes.error) return encRes;
  const compRes = normalizeWhitelistList(cap.compute?.list, COMPUTE_ORDER, 'compute.list');
  if (compRes.error) return compRes;

  const decode = (decState === 'not_tested' || (isErrorCard && decRes.list.length === 0))
    ? '—'
    : (decRes.list.length > 0 ? decRes.list.join(' / ') : '无');
  const encode = (encState === 'not_tested' || (isErrorCard && encRes.list.length === 0))
    ? '—'
    : (encRes.list.length > 0 ? encRes.list.join(' / ') : '无');
  const compute = (compState === 'not_tested' || (isErrorCard && compRes.list.length === 0))
    ? '—'
    : (compRes.list.length > 0 ? compRes.list.join(' / ') : '无');

  // Cross-field physical invariants
  const hasDx = directx !== '无' && directx !== '—';
  const hasDx12 = directx.startsWith('12_') || directx.startsWith('DX12 ');
  const hasGl = opengl !== '无' && opengl !== '—';
  const hasVk = vulkan !== '无' && vulkan !== '—';
  const hasDec = decode !== '无' && decode !== '—';
  const hasEnc = encode !== '无' && encode !== '—';
  const hasComp = compute !== '无' && compute !== '—';

  if (isErrorCard && (wddm || hasDx || hasGl || hasVk || hasDec || hasEnc || hasComp)) {
    return { error: 'Non-zero deviceStatus cannot report active capabilities or WDDM' };
  }
  if (compRes.list.includes('CUDA') && (vendorId !== '10DE' || arch !== 'X64')) {
    return { error: 'CUDA requires NVIDIA X64 adapter' };
  }
  if (compRes.list.includes('DirectML') && !hasDx12) {
    return { error: 'DirectML requires DirectX 12 support' };
  }
  if ((hasDec || hasEnc) && !hasDx) {
    return { error: 'Hardware video codecs require DirectX support' };
  }

  return {
    normalized: {
      eventId,
      gpuId,
      busNamespace,
      vendorId,
      deviceId,
      vendor,
      model,
      mode: isGpuPv ? 'gpupv' : 'native',
      isGpuPv,
      deviceStatus,
      guestBuild: osBuildRes.value,
      hostBuild: isGpuPv ? hostBuildRes.value : '',
      arch,
      driverVersion,
      wddm,
      presentAdapter,
      probeVersion,
      directx,
      opengl,
      vulkan,
      decode,
      encode,
      compute,
    },
  };
}

function toCheckCell(text) {
  const clean = String(text || '').trim();
  if (clean === '—' || clean.toLowerCase() === 'unknown' || clean.toLowerCase() === 'not_tested') {
    return { state: 'unknown', text: '—' };
  }
  if (!clean || clean === '无' || clean.toLowerCase() === 'none') {
    return { state: 'no', text: '无' };
  }
  return { state: 'ok', text: clean };
}

function toIso(unixSec) {
  if (!unixSec) return '';
  return new Date(Number(unixSec) * 1000).toISOString();
}

function mapIndexModelRow(m) {
  return {
    id: m.gpu_id,
    vendor: m.canonical_vendor,
    hardware_id: m.vendor_id && m.device_id ? `${m.vendor_id}:${m.device_id}` : '',
    model: m.canonical_name,
    identity_state: m.state,
    gpupv_samples: Number(m.gpupv_obs || 0),
    gpupv_sources: Number(m.gpupv_sources || 0),
    native_samples: Number(m.native_obs || 0),
    samples: Number(m.total_obs || 0),
    last_reported_at: m.last_ts ? toIso(m.last_ts) : toIso(m.decided_at),
  };
}

function compareIndexRows(a, b) {
  const va = a.identity_state === 'verified' ? 1 : 0;
  const vb = b.identity_state === 'verified' ? 1 : 0;
  if (vb !== va) return vb - va;
  const sa = Number(a.gpupv_sources || 0);
  const sb = Number(b.gpupv_sources || 0);
  if (sb !== sa) return sb - sa;
  const ta = String(a.last_reported_at || '');
  const tb = String(b.last_reported_at || '');
  if (tb !== ta) return tb.localeCompare(ta);
  return String(a.id || '').localeCompare(String(b.id || ''));
}

async function publishSnapshots(env, changedGpuId, { forceFullIndex = false } = {}) {
  const db = env.GPU_COMPAT_DB;
  const bucket = env.WOW_PACKAGES;
  if (!db || !bucket) return;

  const nowMs = Date.now();
  const generatedAt = new Date(nowMs).toISOString();

  // 1. Rebuild per-model snapshot strictly scoped to changedGpuId
  if (changedGpuId) {
    const ident = await db
      .prepare('SELECT gpu_id, bus_namespace, vendor_id, device_id, canonical_vendor, canonical_name, state, decided_at FROM gpu_identity WHERE gpu_id = ?')
      .bind(changedGpuId)
      .first();

    if (ident && (ident.state === 'verified' || ident.state === 'community')) {
      const { results: envOutcomes } = await db
        .prepare(`
          SELECT
            e.env_id, e.mode, e.device_status, e.guest_build, e.host_build, e.arch,
            e.driver_version, e.wddm, e.present_adapter,
            o.outcome_hash, o.directx, o.opengl, o.vulkan, o.decode, o.encode, o.compute,
            COUNT(o.event_id) AS obs_count,
            MAX(o.received_at) AS last_ts,
            (SELECT COUNT(DISTINCT s.source_group) FROM outcome_support s WHERE s.env_id = e.env_id AND s.outcome_hash = o.outcome_hash) AS source_count
          FROM gpu_environment e
          JOIN gpu_observation o ON o.env_id = e.env_id
          WHERE e.gpu_id = ?
          GROUP BY e.env_id, o.outcome_hash
          ORDER BY (CASE WHEN e.mode = 'gpupv' THEN 1 ELSE 0 END) DESC, source_count DESC, obs_count DESC, last_ts DESC
          LIMIT 200
        `)
        .bind(changedGpuId)
        .all();

      const reports = (envOutcomes || []).map((r) => ({
        env_id: r.env_id,
        time: toIso(r.last_ts),
        count: Number(r.obs_count || 1),
        sources: Number(r.source_count || 0),
        device_status: Number(r.device_status || 0),
        is_gpupv: r.mode === 'gpupv',
        present_adapter: r.present_adapter || '',
        os_build: r.guest_build || '',
        host_build: r.host_build || '',
        arch: r.arch || '',
        driver: r.driver_version || '',
        wddm: r.wddm || '',
        directx: toCheckCell(r.directx),
        opengl: toCheckCell(r.opengl),
        vulkan: toCheckCell(r.vulkan),
        decode: toCheckCell(r.decode),
        encode: toCheckCell(r.encode),
        compute: toCheckCell(r.compute),
      }));

      const modelPayload = {
        schema_version: 5,
        source: 'r2-snapshot',
        generated_at: generatedAt,
        gpu_id: ident.gpu_id,
        vendor: ident.canonical_vendor,
        hardware_id: ident.vendor_id && ident.device_id ? `${ident.vendor_id}:${ident.device_id}` : '',
        model: ident.canonical_name,
        identity_state: ident.state,
        recent_reports: reports,
      };

      await bucket.put(
        `${SNAPSHOT_PREFIX}/models/${ident.gpu_id}.json`,
        JSON.stringify(modelPayload),
        { httpMetadata: { contentType: 'application/json; charset=utf-8' } },
      );
    }
  }

  // 2. Throttle full-table index rebuilds; use single-GPU incremental update within the 60s window
  if (changedGpuId && !forceFullIndex) {
    try {
      const existingObj = await bucket.get(SNAPSHOT_INDEX_KEY);
      if (existingObj) {
        const existingIndex = typeof existingObj.json === 'function'
          ? await existingObj.json()
          : JSON.parse(await new Response(existingObj.body).text());
        const lastFullSyncMs = Date.parse(existingIndex?.full_sync_at || existingIndex?.generated_at || '');
        if (
          existingIndex &&
          existingIndex.schema_version === 5 &&
          Array.isArray(existingIndex.rows) &&
          Number.isFinite(lastFullSyncMs) &&
          nowMs - lastFullSyncMs >= 0 &&
          nowMs - lastFullSyncMs < INDEX_FULL_REBUILD_THROTTLE_MS
        ) {
          const singleModel = await db.prepare(`
            SELECT
              i.gpu_id, i.bus_namespace, i.vendor_id, i.device_id, i.canonical_vendor, i.canonical_name, i.state, i.decided_at,
              COALESCE(SUM(CASE WHEN e.mode = 'gpupv' THEN 1 ELSE 0 END), 0) AS gpupv_obs,
              COALESCE(SUM(CASE WHEN e.mode = 'native' THEN 1 ELSE 0 END), 0) AS native_obs,
              COUNT(o.event_id) AS total_obs,
              COUNT(DISTINCT CASE WHEN e.mode = 'gpupv' THEN o.source_group END) AS gpupv_sources,
              MAX(o.received_at) AS last_ts
            FROM gpu_identity i
            LEFT JOIN gpu_observation o ON o.gpu_id = i.gpu_id
            LEFT JOIN gpu_environment e ON e.env_id = o.env_id
            WHERE i.gpu_id = ? AND i.state IN ('verified', 'community')
            GROUP BY i.gpu_id
          `).bind(changedGpuId).first();

          const nextRows = existingIndex.rows.filter((r) => r && r.id !== changedGpuId);
          if (singleModel) {
            nextRows.push(mapIndexModelRow(singleModel));
          }
          nextRows.sort(compareIndexRows);
          const trimmedRows = nextRows.slice(0, 500);
          const totalGpupv = trimmedRows.reduce((sum, r) => sum + Number(r.gpupv_samples || 0), 0);
          const latestUpdatedAt = trimmedRows.reduce((max, r) => (r.last_reported_at > max ? r.last_reported_at : max), '');

          await bucket.put(
            SNAPSHOT_INDEX_KEY,
            JSON.stringify({
              schema_version: 5,
              source: 'r2-snapshot',
              generated_at: generatedAt,
              full_sync_at: existingIndex.full_sync_at || existingIndex.generated_at,
              updated_at: latestUpdatedAt || generatedAt,
              total_reports: totalGpupv,
              rows: trimmedRows,
            }),
            { httpMetadata: { contentType: 'application/json; charset=utf-8' } },
          );
          return;
        }
      }
    } catch {
      // Fall through to full index rebuild if existing R2 index cannot be read/parsed
    }
  }

  // Full public index snapshot rebuild (ONLY verified & community models; never expose pending counts)
  const { results: pubModels } = await db.prepare(`
      SELECT
        i.gpu_id, i.bus_namespace, i.vendor_id, i.device_id, i.canonical_vendor, i.canonical_name, i.state, i.decided_at,
        COALESCE(SUM(CASE WHEN e.mode = 'gpupv' THEN 1 ELSE 0 END), 0) AS gpupv_obs,
        COALESCE(SUM(CASE WHEN e.mode = 'native' THEN 1 ELSE 0 END), 0) AS native_obs,
        COUNT(o.event_id) AS total_obs,
        COUNT(DISTINCT CASE WHEN e.mode = 'gpupv' THEN o.source_group END) AS gpupv_sources,
        MAX(o.received_at) AS last_ts
      FROM gpu_identity i
      LEFT JOIN gpu_observation o ON o.gpu_id = i.gpu_id
      LEFT JOIN gpu_environment e ON e.env_id = o.env_id
      WHERE i.state IN ('verified', 'community')
      GROUP BY i.gpu_id
      ORDER BY (CASE WHEN i.state = 'verified' THEN 1 ELSE 0 END) DESC, gpupv_sources DESC, last_ts DESC, i.gpu_id ASC
      LIMIT 500
    `).all();

  const rows = (pubModels || []).map(mapIndexModelRow);
  const totalGpupv = rows.reduce((sum, r) => sum + r.gpupv_samples, 0);
  const latestUpdatedAt = rows.reduce((max, r) => (r.last_reported_at > max ? r.last_reported_at : max), '');

  const indexPayload = {
    schema_version: 5,
    source: 'r2-snapshot',
    generated_at: generatedAt,
    full_sync_at: generatedAt,
    updated_at: latestUpdatedAt || generatedAt,
    total_reports: totalGpupv,
    rows,
  };

  await bucket.put(
    SNAPSHOT_INDEX_KEY,
    JSON.stringify(indexPayload),
    { httpMetadata: { contentType: 'application/json; charset=utf-8' } },
  );
}

async function scheduleSnapshotPublish(env, ctx, gpuId, options = {}) {
  const task = publishSnapshots(env, gpuId, options).catch((err) => {
    console.error('Snapshot publish error', gpuId, err instanceof Error ? err.stack || err.message : String(err));
  });
  if (ctx && typeof ctx.waitUntil === 'function') {
    ctx.waitUntil(task);
    return;
  }
  await task;
}

// Public GET/HEAD: ZERO D1 queries (strictly reads R2 snapshot or static asset fallback)
async function handleGpuCompatGet(request, env) {
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  const bucket = env.WOW_PACKAGES;
  if (bucket) {
    const obj = request.method === 'HEAD'
      ? await bucket.head(SNAPSHOT_INDEX_KEY)
      : await bucket.get(SNAPSHOT_INDEX_KEY);
    if (obj) {
      return new Response(request.method === 'HEAD' ? null : obj.body, {
        status: 200,
        headers: {
          'Content-Type': 'application/json; charset=utf-8',
          'Cache-Control': 'public, max-age=15, stale-while-revalidate=60',
          ETag: obj.httpEtag,
        },
      });
    }
  }
  if (env.ASSETS) {
    const resp = await env.ASSETS.fetch(request);
    return new Response(request.method === 'HEAD' ? null : resp.body, { status: resp.status, headers: resp.headers });
  }
  return jsonResponse({ error: 'Not Found' }, 404);
}

// Per-model detail GET/HEAD: ZERO D1 queries (strictly reads R2 per-model snapshot)
async function handleGpuModelGet(request, env, gpuId) {
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  if (!RE_SAFE_GPU_ID.test(gpuId)) {
    return new Response(null, { status: 404 });
  }
  const bucket = env.WOW_PACKAGES;
  if (bucket) {
    const key = `${SNAPSHOT_PREFIX}/models/${gpuId}.json`;
    const obj = request.method === 'HEAD' ? await bucket.head(key) : await bucket.get(key);
    if (obj) {
      return new Response(request.method === 'HEAD' ? null : obj.body, {
        status: 200,
        headers: {
          'Content-Type': 'application/json; charset=utf-8',
          'Cache-Control': 'public, max-age=15, stale-while-revalidate=60',
          ETag: obj.httpEtag,
        },
      });
    }
  }
  return new Response(null, { status: 404 });
}

async function handleGpuReportPost(request, env, ctx) {
  if (request.method === 'OPTIONS') {
    return new Response(null, { status: 204, headers: { Allow: 'POST, OPTIONS' } });
  }
  if (request.method !== 'POST') {
    return new Response(null, { status: 405, headers: { Allow: 'POST, OPTIONS' } });
  }

  const voteSecret = resolveVoteHmacSecret(request, env);
  if (!voteSecret) {
    return jsonResponse({ error: 'Service misconfigured: missing VOTE_HMAC_SECRET' }, 503, { 'Cache-Control': 'no-store' });
  }

  const readRes = await readBoundedJson(request, MAX_REPORT_BYTES);
  if (readRes.error) return readRes.error;

  const valRes = validateAndNormalizeReport(readRes.body);
  if (valRes.error) {
    console.warn('gpu-report dropped:validation', valRes.error);
    return opaqueAccepted();
  }
  const n = valRes.normalized;

  const db = env.GPU_COMPAT_DB;
  if (!db) {
    return opaqueAccepted();
  }

  const nowSec = Math.floor(Date.now() / 1000);
  const epoch = Math.floor(nowSec / EPOCH_SECONDS);
  const utcDay = new Date(nowSec * 1000).toISOString().slice(0, 10);
  const { sourceGroup, hasNetworkVote, asn } = await computeSourceGroup(request, voteSecret, epoch);

  const canonicalPayload = JSON.stringify([
    n.gpuId, n.vendor, n.model, n.mode, n.deviceStatus,
    n.guestBuild, n.hostBuild, n.arch, n.driverVersion, n.wddm, n.presentAdapter,
    n.directx, n.opengl, n.vulkan, n.decode, n.encode, n.compute, n.probeVersion,
  ]);
  const payloadHash = (await sha256Hex(canonicalPayload)).slice(0, 32);
  const eventId = n.eventId || `srv-${(await sha256Hex(`${sourceGroup}|${Math.floor(nowSec / 3600)}|${payloadHash}`)).slice(0, 32)}`;

  // 1. Idempotency check (same eventId => 0 D1 writes; allow retry repair if R2 snapshot is missing)
  const existingObs = await db
    .prepare('SELECT payload_hash, disposition FROM gpu_observation WHERE event_id = ?')
    .bind(eventId)
    .first();
  if (existingObs) {
    if (existingObs.payload_hash !== payloadHash) {
      console.warn('gpu-report dropped:event_conflict', eventId);
      return opaqueAccepted();
    }
    if (existingObs.disposition === 'accepted' && env.WOW_PACKAGES) {
      const [modelHead, indexHead] = await Promise.all([
        env.WOW_PACKAGES.head(`${SNAPSHOT_PREFIX}/models/${n.gpuId}.json`),
        env.WOW_PACKAGES.head(SNAPSHOT_INDEX_KEY),
      ]);
      if (!modelHead || !indexHead) {
        await scheduleSnapshotPublish(env, ctx, n.gpuId, { forceFullIndex: !indexHead });
      }
    }
    return opaqueAccepted();
  }

  // 2. Check existing identity & soft per-source anti-flood (shadow-drop silently on excess)
  const [identRow, srcStats] = await Promise.all([
    db.prepare('SELECT gpu_id, state FROM gpu_identity WHERE gpu_id = ?').bind(n.gpuId).first(),
    hasNetworkVote
      ? db.prepare(`
          SELECT
            COUNT(*) AS obs_1h,
            COUNT(DISTINCT CASE WHEN i.created_at > ? THEN o.gpu_id END) AS new_models_1h
          FROM gpu_observation o
          JOIN gpu_identity i ON i.gpu_id = o.gpu_id
          WHERE o.source_group = ? AND o.received_at > ?
        `).bind(nowSec - 3600, sourceGroup, nowSec - 3600).first()
      : Promise.resolve({ obs_1h: 0, new_models_1h: 0 }),
  ]);

  const isNewIdentity = !identRow;
  if (hasNetworkVote && Number(srcStats?.obs_1h || 0) >= MAX_OBS_PER_SOURCE_HOUR) {
    console.warn('gpu-report dropped:source_hourly_limit', sourceGroup.slice(0, 8));
    return opaqueAccepted();
  }
  if (hasNetworkVote && isNewIdentity && Number(srcStats?.new_models_1h || 0) >= MAX_NEW_MODELS_PER_SOURCE_HOUR) {
    console.warn('gpu-report dropped:new_model_limit', sourceGroup.slice(0, 8));
    return opaqueAccepted();
  }

  // 3. Atomic UTC-day global D1 write budget reservation (shadow-drop silently if exhausted)
  const estWrites = isNewIdentity ? 8 : 6;
  const newIdInc = isNewIdentity ? 1 : 0;
  await db
    .prepare('INSERT OR IGNORE INTO daily_budget (utc_day, writes_used, new_identities, updated_at) VALUES (?, 0, 0, ?)')
    .bind(utcDay, nowSec)
    .run();
  const budgetRes = await db
    .prepare(`
      UPDATE daily_budget
      SET writes_used = writes_used + ?, new_identities = new_identities + ?, updated_at = ?
      WHERE utc_day = ? AND writes_used + ? <= ? AND new_identities + ? <= ?
    `)
    .bind(estWrites, newIdInc, nowSec, utcDay, estWrites, DAILY_WRITE_BUDGET, newIdInc, DAILY_NEW_IDENTITY_BUDGET)
    .run();
  if (!budgetRes.meta || budgetRes.meta.changes === 0) {
    console.warn('gpu-report dropped:daily_budget_exhausted', utcDay);
    return opaqueAccepted();
  }

  // 4. Compute immutable env_id (full exact driver, guest/host build, wddm, presentAdapter) & outcome_hash
  const envId = (await sha256Hex(JSON.stringify([
    'v5', n.gpuId, n.mode, n.deviceStatus, n.guestBuild, n.hostBuild, n.arch, n.driverVersion, n.wddm, n.presentAdapter,
  ]))).slice(0, 32);
  const outcomeHash = (await sha256Hex(JSON.stringify([
    n.directx, n.opengl, n.vulkan, n.decode, n.encode, n.compute,
  ]))).slice(0, 24);

  // Auto-publish valid new hardware immediately as 'community' (zero manual review needed).
  // Existing identities keep their locked canonical_name and state ('verified', 'community', or admin-'hidden').
  const identityState = identRow ? identRow.state : 'community';
  const disposition = (identityState === 'verified' || identityState === 'community') ? 'accepted' : 'quarantined';
  const candidateNorm = normalizeModelComparable(n.model);

  const stmts = [
    // Never overwrite existing canonical_name or state!
    db.prepare(`
      INSERT OR IGNORE INTO gpu_identity (
        gpu_id, bus_namespace, vendor_id, device_id, canonical_vendor, canonical_name, authority_ref, state, created_at, decided_at
      ) VALUES (?, ?, ?, ?, ?, ?, 'auto_publish', 'community', ?, ?)
    `).bind(n.gpuId, n.busNamespace, n.vendorId, n.deviceId, n.vendor, n.model, nowSec, nowSec),
    // Never overwrite existing environment!
    db.prepare(`
      INSERT OR IGNORE INTO gpu_environment (
        env_id, gpu_id, mode, device_status, guest_build, host_build, arch, driver_version, wddm, present_adapter, created_at
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
    `).bind(envId, n.gpuId, n.mode, n.deviceStatus, n.guestBuild, n.hostBuild, n.arch, n.driverVersion, n.wddm, n.presentAdapter, nowSec),
    // Append-only observation
    db.prepare(`
      INSERT INTO gpu_observation (
        event_id, payload_hash, gpu_id, env_id, reported_vendor, reported_name, probe_version,
        directx, opengl, vulkan, decode, encode, compute, outcome_hash,
        source_group, asn, received_at, disposition, reason
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, '')
    `).bind(
      eventId, payloadHash, n.gpuId, envId, n.vendor, n.model, n.probeVersion,
      n.directx, n.opengl, n.vulkan, n.decode, n.encode, n.compute, outcomeHash,
      sourceGroup, asn, nowSec, disposition,
    ),
  ];

  if (hasNetworkVote) {
    stmts.push(
      db.prepare(`
        INSERT OR IGNORE INTO outcome_support (env_id, outcome_hash, epoch, source_group, asn, first_seen)
        VALUES (?, ?, ?, ?, ?, ?)
      `).bind(envId, outcomeHash, epoch, sourceGroup, asn, nowSec),
    );
    if (n.busNamespace !== 'wmi') {
      stmts.push(
        db.prepare(`
          INSERT INTO name_vote (gpu_id, election_epoch, source_group, candidate_norm, candidate_display, asn, first_seen, disputed)
          VALUES (?, ?, ?, ?, ?, ?, ?, 0)
          ON CONFLICT(gpu_id, election_epoch, source_group) DO UPDATE SET
            disputed = CASE WHEN name_vote.candidate_norm != excluded.candidate_norm THEN 1 ELSE name_vote.disputed END
        `).bind(n.gpuId, epoch, sourceGroup, candidateNorm, n.model, asn, nowSec),
      );
    }
  }

  await db.batch(stmts);

  // 5. Promote any legacy pending identity immediately if encountered
  if (identityState === 'pending') {
    await db
      .prepare(`
        UPDATE gpu_identity
        SET canonical_name = CASE WHEN canonical_name = '' THEN ? ELSE canonical_name END,
            authority_ref = 'auto_publish',
            state = 'community',
            decided_at = ?
        WHERE gpu_id = ? AND state = 'pending'
      `)
      .bind(n.model, nowSec, n.gpuId)
      .run();
  }
  const finalState = identityState === 'pending' ? 'community' : identityState;

  // 6. Publish static R2 snapshots asynchronously for visible models (skip admin-hidden identities)
  if (finalState === 'verified' || finalState === 'community') {
    await scheduleSnapshotPublish(env, ctx, n.gpuId);
  }

  return opaqueAccepted();
}

async function serveSurvivalcraftDigest(request, env) {
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  const bucket = env.WOW_PACKAGES;
  if (!bucket) return null;
  const metadata = await bucket.head(SURVIVALCRAFT_KEY);
  if (!metadata) return null;

  let hash = metadata.checksums?.sha256;
  if (!hash) {
    const object = await bucket.get(SURVIVALCRAFT_KEY, { onlyIf: { etagMatches: metadata.etag } });
    if (!object?.body) {
      return new Response('Release changed\n', { status: 409, headers: { 'Cache-Control': 'no-store' } });
    }
    if (typeof crypto.DigestStream === 'function') {
      const digest = new crypto.DigestStream('SHA-256');
      await object.body.pipeTo(digest);
      hash = await digest.digest;
    } else {
      const reader = object.body.getReader();
      const chunks = [];
      let total = 0;
      for (;;) {
        const { done, value } = await reader.read();
        if (done) break;
        chunks.push(value);
        total += value.byteLength;
      }
      const merged = new Uint8Array(total);
      let offset = 0;
      for (const chunk of chunks) {
        merged.set(chunk, offset);
        offset += chunk.byteLength;
      }
      hash = await crypto.subtle.digest('SHA-256', merged);
    }
  }

  const bodyText = `${toHex(hash)}\n`;
  return new Response(request.method === 'HEAD' ? null : bodyText, {
    headers: {
      'Content-Type': 'text/plain; charset=utf-8',
      'Cache-Control': 'no-cache',
      ETag: metadata.httpEtag,
    },
  });
}

async function serveSurvivalcraftPackage(request, env) {
  const bucket = env.WOW_PACKAGES;
  if (!bucket) return null;
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  const metadataOnly = request.method === 'HEAD';
  const object = metadataOnly
    ? await bucket.head(SURVIVALCRAFT_KEY)
    : await bucket.get(SURVIVALCRAFT_KEY);
  if (!object) return null;

  return new Response(metadataOnly ? null : object.body, {
    headers: {
      'Content-Type': 'application/octet-stream',
      'Content-Length': String(object.size),
      ETag: object.httpEtag,
      'Cache-Control': 'no-cache',
      'Cross-Origin-Resource-Policy': 'same-origin',
    },
  });
}

function getDefaultEdgeCache() {
  return typeof caches !== 'undefined' && caches?.default ? caches.default : null;
}

function scheduleBackground(ctx, promise) {
  const safePromise = Promise.resolve(promise).catch((err) => {
    console.warn('Background CDN cache task failed', err instanceof Error ? err.message : String(err));
  });
  if (ctx && typeof ctx.waitUntil === 'function') {
    ctx.waitUntil(safePromise);
  }
}

async function sha256HexBytes(bytes) {
  return toHex(await crypto.subtle.digest('SHA-256', bytes));
}

function isValidLinuxGpuPvSums(text) {
  if (typeof text !== 'string' || !text.trim()) return false;
  let bundleEntryCount = 0;
  for (const rawLine of text.split(/\r?\n/)) {
    const line = rawLine.trim();
    if (!line) continue;
    const match = RE_SHA256_SUM_LINE.exec(line);
    if (!match) return false;
    const fileName = match[2].trim();
    if (RE_LINUX_GPUPV_ASSET.test(fileName)) {
      bundleEntryCount++;
    }
  }
  return bundleEntryCount > 0;
}

async function readBoundedBytes(response, maxBytes) {
  const clHeader = response.headers.get('Content-Length');
  if (clHeader && Number(clHeader) > maxBytes) {
    return { exceeded: true };
  }
  if (!response.body) {
    return { bytes: new Uint8Array(0) };
  }
  const reader = response.body.getReader();
  const chunks = [];
  let total = 0;
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    total += value.byteLength;
    if (total > maxBytes) {
      try { await reader.cancel(); } catch {}
      return { exceeded: true };
    }
    chunks.push(value);
  }
  const merged = new Uint8Array(total);
  let offset = 0;
  for (const c of chunks) {
    merged.set(c, offset);
    offset += c.byteLength;
  }
  return { bytes: merged };
}

function isZipHeader(bytes) {
  return bytes.byteLength >= 4
    && bytes[0] === 0x50
    && bytes[1] === 0x4b
    && bytes[2] === 0x03
    && bytes[3] === 0x04;
}

async function handleLinuxGpuPvSums(request, env, ctx) {
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  const isHead = request.method === 'HEAD';
  const cache = getDefaultEdgeCache();
  const cacheKey = new Request(`${LINUX_GPUPV_CANONICAL_ORIGIN}${LINUX_GPUPV_PREFIX}SHA256SUMS`, { method: 'GET' });

  if (cache) {
    const cached = await cache.match(cacheKey);
    if (cached) {
      return isHead
        ? new Response(null, { status: cached.status, headers: cached.headers })
        : cached;
    }
  }

  const r2Key = `${LINUX_GPUPV_R2_PREFIX}/SHA256SUMS`;
  const bucket = env.WOW_PACKAGES;
  const upstreamUrl = `${LINUX_GPUPV_UPSTREAM_BASE}/latest/download/SHA256SUMS`;

  let normalizedText = null;
  let source = 'upstream';
  try {
    const upstream = await fetch(upstreamUrl, {
      method: 'GET',
      redirect: 'follow',
      headers: {
        'User-Agent': 'ExHyperV-CDN/2.0',
        Accept: 'text/plain, */*',
      },
    });
    if (upstream.ok) {
      const readRes = await readBoundedBytes(upstream, LINUX_GPUPV_MAX_SUMS_BYTES);
      if (!readRes.exceeded && readRes.bytes) {
        const text = new TextDecoder().decode(readRes.bytes);
        if (isValidLinuxGpuPvSums(text)) {
          normalizedText = `${text.replace(/\r\n/g, '\n').trimEnd()}\n`;
        }
      }
    }
  } catch (error) {
    console.warn('Linux GPU-PV SHA256SUMS upstream fetch failed', error instanceof Error ? error.message : String(error));
  }

  if (!normalizedText && bucket) {
    const fallbackObj = await bucket.get(r2Key);
    if (fallbackObj) {
      const fallbackText = await fallbackObj.text();
      if (isValidLinuxGpuPvSums(fallbackText)) {
        normalizedText = `${fallbackText.replace(/\r\n/g, '\n').trimEnd()}\n`;
        source = 'r2-fallback';
      }
    }
  }

  if (!normalizedText) {
    return new Response('Upstream SHA256SUMS unavailable\n', {
      status: 502,
      headers: { 'Cache-Control': 'no-store' },
    });
  }

  const bodyBytes = new TextEncoder().encode(normalizedText);
  const etag = `"${(await sha256HexBytes(bodyBytes)).slice(0, 32)}"`;
  const ttl = source === 'upstream' ? LINUX_GPUPV_SUMS_TTL_SEC : 60;
  const headers = {
    'Content-Type': 'text/plain; charset=utf-8',
    'Content-Length': String(bodyBytes.byteLength),
    ETag: etag,
    'Cache-Control': `public, max-age=${ttl}, s-maxage=${ttl}, stale-while-revalidate=3600`,
    'X-Content-Type-Options': 'nosniff',
    'X-ExHyperV-Source': source,
  };

  if (source === 'upstream' && bucket) {
    scheduleBackground(
      ctx,
      bucket.put(r2Key, bodyBytes, {
        httpMetadata: { contentType: 'text/plain; charset=utf-8' },
      }),
    );
  }
  if (cache) {
    scheduleBackground(ctx, cache.put(cacheKey, new Response(bodyBytes, { status: 200, headers })));
  }

  return new Response(isHead ? null : bodyBytes, { status: 200, headers });
}

async function handleLinuxGpuPvAsset(request, env, ctx, assetName) {
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  const match = RE_LINUX_GPUPV_ASSET.exec(assetName);
  if (!match) {
    return new Response('Not Found\n', { status: 404 });
  }

  const isHead = request.method === 'HEAD';
  const versionTag = match[2];
  const cache = getDefaultEdgeCache();
  const cacheKey = new Request(`${LINUX_GPUPV_CANONICAL_ORIGIN}${LINUX_GPUPV_PREFIX}${assetName}`, { method: 'GET' });

  if (cache) {
    const cached = await cache.match(cacheKey);
    if (cached) {
      return isHead
        ? new Response(null, { status: cached.status, headers: cached.headers })
        : cached;
    }
  }

  const r2Key = `${LINUX_GPUPV_R2_PREFIX}/${assetName}`;
  const bucket = env.WOW_PACKAGES;
  if (bucket) {
    const obj = isHead ? await bucket.head(r2Key) : await bucket.get(r2Key);
    if (obj) {
      const headers = {
        'Content-Type': 'application/zip',
        'Content-Length': String(obj.size),
        ETag: obj.httpEtag,
        'Cache-Control': 'public, max-age=31536000, s-maxage=31536000, immutable',
        'Content-Disposition': `attachment; filename="${assetName}"`,
        'X-Content-Type-Options': 'nosniff',
        'X-ExHyperV-Source': 'r2',
      };
      if (isHead) {
        return new Response(null, { status: 200, headers });
      }
      if (cache && obj.size <= LINUX_GPUPV_MAX_BUFFER_BYTES && typeof obj.body?.tee === 'function') {
        const [toClient, toCache] = obj.body.tee();
        scheduleBackground(ctx, cache.put(cacheKey, new Response(toCache, { status: 200, headers })));
        return new Response(toClient, { status: 200, headers });
      }
      return new Response(obj.body, { status: 200, headers });
    }
  }

  const upstreamUrl = `${LINUX_GPUPV_UPSTREAM_BASE}/download/${encodeURIComponent(versionTag)}/${encodeURIComponent(assetName)}`;
  const upstream = await fetch(upstreamUrl, {
    method: isHead ? 'HEAD' : 'GET',
    redirect: 'follow',
    headers: {
      'User-Agent': 'ExHyperV-CDN/2.0',
      Accept: 'application/zip, application/octet-stream, */*',
    },
  });

  if (upstream.status === 404) {
    return new Response('Not Found\n', { status: 404, headers: { 'Cache-Control': 'public, max-age=60' } });
  }
  if (!upstream.ok) {
    return new Response('Upstream bundle fetch failed\n', {
      status: 502,
      headers: { 'Cache-Control': 'no-store' },
    });
  }

  const clRaw = upstream.headers.get('Content-Length');
  const contentLength = clRaw && /^\d+$/.test(clRaw) ? Number(clRaw) : 0;

  if (isHead) {
    const headers = {
      'Content-Type': 'application/zip',
      ...(contentLength > 0 ? { 'Content-Length': String(contentLength) } : {}),
      'Cache-Control': 'public, max-age=31536000, s-maxage=31536000, immutable',
      'Content-Disposition': `attachment; filename="${assetName}"`,
      'X-Content-Type-Options': 'nosniff',
      'X-ExHyperV-Source': 'upstream',
    };
    return new Response(null, { status: 200, headers });
  }

  if (contentLength > LINUX_GPUPV_MAX_BUFFER_BYTES) {
    const headers = {
      'Content-Type': 'application/zip',
      'Content-Length': String(contentLength),
      'Cache-Control': 'public, max-age=31536000, s-maxage=31536000, immutable',
      'Content-Disposition': `attachment; filename="${assetName}"`,
      'X-Content-Type-Options': 'nosniff',
      'X-ExHyperV-Source': 'upstream-stream',
    };
    return new Response(upstream.body, { status: 200, headers });
  }

  const readRes = await readBoundedBytes(upstream, LINUX_GPUPV_MAX_BUFFER_BYTES);
  if (readRes.exceeded || !readRes.bytes || !isZipHeader(readRes.bytes)) {
    return new Response('Invalid upstream bundle payload\n', {
      status: 502,
      headers: { 'Cache-Control': 'no-store' },
    });
  }

  const bytes = readRes.bytes;
  const etag = `"${(await sha256HexBytes(bytes)).slice(0, 32)}"`;
  const headers = {
    'Content-Type': 'application/zip',
    'Content-Length': String(bytes.byteLength),
    ETag: etag,
    'Cache-Control': 'public, max-age=31536000, s-maxage=31536000, immutable',
    'Content-Disposition': `attachment; filename="${assetName}"`,
    'X-Content-Type-Options': 'nosniff',
    'X-ExHyperV-Source': 'upstream',
  };

  if (bucket) {
    scheduleBackground(
      ctx,
      bucket.put(r2Key, bytes, {
        httpMetadata: { contentType: 'application/zip' },
      }),
    );
  }
  if (cache) {
    scheduleBackground(ctx, cache.put(cacheKey, new Response(bytes, { status: 200, headers })));
  }

  return new Response(bytes, { status: 200, headers });
}

function appendVaryHeader(headers, value) {
  const existing = headers.get('Vary');
  if (!existing) {
    headers.set('Vary', value);
    return;
  }
  const parts = existing.split(',').map((item) => item.trim().toLowerCase());
  if (!parts.includes(value.toLowerCase())) {
    headers.set('Vary', `${existing}, ${value}`);
  }
}

function withApiCors(request, response, allowMethods, allowHeaders = '') {
  const origin = request.headers.get('Origin');
  if (!origin || !ALLOWED_API_ORIGINS.has(origin)) {
    return response;
  }
  const headers = new Headers(response.headers);
  headers.set('Access-Control-Allow-Origin', origin);
  headers.set('Access-Control-Allow-Methods', allowMethods);
  if (allowHeaders) {
    headers.set('Access-Control-Allow-Headers', allowHeaders);
  }
  if (request.method === 'OPTIONS') {
    headers.set('Access-Control-Max-Age', '86400');
  }
  appendVaryHeader(headers, 'Origin');
  return new Response(response.body, {
    status: response.status,
    statusText: response.statusText,
    headers,
  });
}

function shouldRedirectDemoPathToMain(pathname) {
  return (
    pathname === '/os' ||
    pathname.startsWith('/os/') ||
    pathname === '/docs' ||
    pathname.startsWith('/docs/') ||
    pathname === '/api' ||
    pathname === '/api/' ||
    pathname === '/api/index.html' ||
    pathname === '/api/API.json' ||
    pathname === '/api/API.md'
  );
}

async function handleCheckHost(request, env, url) {
  if (url.pathname !== '/' && url.pathname !== '/check.ps1') {
    return new Response('Not Found\n', { status: 404, headers: { 'Cache-Control': 'no-store' } });
  }
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  if (!env.ASSETS) {
    return new Response('Not Found\n', { status: 404 });
  }
  const assetUrl = new URL('/check.ps1', url.origin);
  const resp = await env.ASSETS.fetch(new Request(assetUrl, { method: request.method }));
  if (!resp.ok) return resp;
  const headers = new Headers(resp.headers);
  headers.set('Content-Type', 'text/plain; charset=utf-8');
  headers.set('Cache-Control', 'public, max-age=0, must-revalidate');
  headers.set('X-Content-Type-Options', 'nosniff');
  return new Response(request.method === 'HEAD' ? null : resp.body, {
    status: resp.status,
    headers,
  });
}

export default {
  async fetch(request, env, ctx) {
    const url = new URL(request.url);
    const host = url.hostname.toLowerCase();
    try {
      if (host === CHECK_SITE_HOST) {
        return await handleCheckHost(request, env, url);
      }
      if (url.pathname === '/api/gpu-compat.json') {
        if (request.method === 'OPTIONS') {
          return withApiCors(request, new Response(null, { status: 204, headers: { Allow: 'GET, HEAD, OPTIONS' } }), 'GET, HEAD, OPTIONS');
        }
        return withApiCors(request, await handleGpuCompatGet(request, env), 'GET, HEAD, OPTIONS');
      }
      if (url.pathname.startsWith('/api/gpu-models/') && url.pathname.endsWith('.json')) {
        if (request.method === 'OPTIONS') {
          return withApiCors(request, new Response(null, { status: 204, headers: { Allow: 'GET, HEAD, OPTIONS' } }), 'GET, HEAD, OPTIONS');
        }
        const gpuId = url.pathname.slice('/api/gpu-models/'.length, -'.json'.length);
        return withApiCors(request, await handleGpuModelGet(request, env, gpuId), 'GET, HEAD, OPTIONS');
      }
      if (url.pathname === '/api/gpu-report') {
        return withApiCors(request, await handleGpuReportPost(request, env, ctx), 'POST, OPTIONS', 'Content-Type');
      }
      if (url.pathname === `${LINUX_GPUPV_PREFIX}SHA256SUMS`) {
        return await handleLinuxGpuPvSums(request, env, ctx);
      }
      if (url.pathname.startsWith(LINUX_GPUPV_PREFIX)) {
        const assetName = url.pathname.slice(LINUX_GPUPV_PREFIX.length);
        return await handleLinuxGpuPvAsset(request, env, ctx, assetName);
      }
      if (host === API_SITE_HOST) {
        return new Response('Not Found\n', { status: 404, headers: { 'Cache-Control': 'no-store' } });
      }
      if (url.pathname === '/packages/survivalcraft-api.wow') {
        const response = await serveSurvivalcraftPackage(request, env);
        if (response) return response;
      }
      if (url.pathname === '/packages/survivalcraft-api.sha256') {
        const response = await serveSurvivalcraftDigest(request, env);
        if (response) return response;
      }
      if (host === DEMO_SITE_HOST) {
        if (url.pathname === '/') {
          return Response.redirect(`https://${DEMO_SITE_HOST}/desktop/`, 302);
        }
        if (url.pathname === '/check.ps1') {
          return Response.redirect(`https://${CHECK_SITE_HOST}/`, 302);
        }
        if (shouldRedirectDemoPathToMain(url.pathname)) {
          return Response.redirect(`${PUBLIC_SITE_ORIGIN}${url.pathname}${url.search}`, 302);
        }
      }
    } catch (error) {
      console.error(
        'Worker error',
        url.pathname,
        error instanceof Error ? error.stack || error.message : String(error),
      );
      return new Response('Upstream storage error\n', { status: 502, headers: { 'Cache-Control': 'no-store' } });
    }

    if (env.ASSETS) {
      return env.ASSETS.fetch(request);
    }
    return new Response('Not Found\n', { status: 404 });
  },
};
