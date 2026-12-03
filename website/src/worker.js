const SURVIVALCRAFT_KEY = 'survivalcraft-api.wow';
const BLACKLISTED_VENDOR_IDS = new Set(['1414', '1234', '15AD', '80EE', '1AF4', '1AB8']);
const BLACKLISTED_MODEL_RE = /microsoft basic|microsoft virtual render driver|hyper-v video|hyper-v 视频|remote display|warp|vmware|virtualbox|qxl|paravirtual|virtual display|parsec|nimue/i;
const RATE_LIMIT_WINDOW_SEC = 3600;
const RATE_LIMIT_MAX_PER_HOUR = 10;
const DECODE_ORDER = ['H.264', 'HEVC', 'HEVC-10bit', 'VP9', 'VP9-10bit', 'AV1', 'AV1-Profile1'];
const ENCODE_ORDER = ['H.264', 'HEVC', 'VP9', 'AV1'];
const COMPUTE_ORDER = ['CUDA', 'OpenCL', 'DirectML'];

function canonicalJoin(items, order) {
  if (!Array.isArray(items) || items.length === 0) return '无';
  const set = new Set(items.map((x) => String(x || '').trim()).filter(Boolean));
  const ordered = order.filter((k) => set.has(k));
  for (const extra of set) {
    if (!order.includes(extra)) ordered.push(extra);
  }
  return ordered.length > 0 ? ordered.join(' / ') : '无';
}

function slugifyModel(vendor, model) {
  const v = String(vendor || '').trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
  const m = String(model || '').trim().toLowerCase().replace(/[^a-z0-9]+/g, '-').replace(/^-|-$/g, '');
  return `model-${v ? `${v}-` : ''}${m || 'unknown'}`;
}

function normalizeModelComparable(model) {
  return String(model || '')
    .toLowerCase()
    .replace(/\(r\)|\(tm\)|\(c\)/g, '')
    .replace(/[^a-z0-9]+/g, ' ')
    .trim();
}

function toHex(buffer) {
  return Array.from(new Uint8Array(buffer), (byte) => byte.toString(16).padStart(2, '0')).join('');
}

async function sha256Hex(text) {
  const data = new TextEncoder().encode(text);
  return toHex(await crypto.subtle.digest('SHA-256', data));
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

function extractMajorBuild(buildStr) {
  const m = String(buildStr || '').trim().match(/^(\d+)/);
  return m ? m[1] : '';
}

function extractMajorMinor(verStr) {
  const m = String(verStr || '').trim().match(/^(\d+\.\d+)/);
  return m ? m[1] : String(verStr || '').trim();
}

function normalizeGpuKey(vendorId, deviceId, vendor, model) {
  const v = String(vendorId || '').trim().toUpperCase();
  const d = String(deviceId || '').trim().toUpperCase();
  if (/^[0-9A-F]{4,8}$/.test(v) && /^[0-9A-F]{4,8}$/.test(d) && !/^0+$/.test(v) && !/^0+$/.test(d) && !BLACKLISTED_VENDOR_IDS.has(v)) {
    return `pci-${v.toLowerCase()}-${d.toLowerCase()}`;
  }
  return slugifyModel(vendor, model);
}

function formatUtcTimestamp(unixSec) {
  if (!unixSec) return '';
  return new Date(Number(unixSec) * 1000).toISOString().replace('T', ' ').slice(0, 19);
}

function toCheckCell(text) {
  const clean = String(text || '').trim();
  if (clean === '—' || clean.toLowerCase() === 'unknown') {
    return { state: 'unknown', text: '—' };
  }
  if (!clean || clean === '无' || clean.toLowerCase() === 'none') {
    return { state: 'no', text: '无' };
  }
  return { state: 'ok', text: clean };
}

function toConfigEntry(cfg) {
  return {
    time: formatUtcTimestamp(cfg.last_seen_at),
    count: Number(cfg.sample_count || 1),
    device_status: Number(cfg.device_status || 0),
    is_gpupv: Boolean(cfg.is_gpupv),
    present_adapter: cfg.present_adapter || '',
    os_build: cfg.os_build || '',
    host_build: cfg.host_build || '',
    arch: cfg.arch || '',
    driver: cfg.driver_version || '',
    wddm: cfg.wddm || '',
    directx: toCheckCell(cfg.directx),
    opengl: toCheckCell(cfg.opengl),
    vulkan: toCheckCell(cfg.vulkan),
    decode: toCheckCell(cfg.decode),
    encode: toCheckCell(cfg.encode),
    compute: toCheckCell(cfg.compute),
  };
}

async function handleGpuCompatGet(request, env) {
  if (request.method !== 'GET' && request.method !== 'HEAD') {
    return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
  }
  const db = env.GPU_COMPAT_DB;
  if (!db) {
    return env.ASSETS ? env.ASSETS.fetch(request) : jsonResponse({ error: 'Not Found' }, 404);
  }

  let baselineRows = [];
  if (env.ASSETS) {
    const baseResp = await env.ASSETS.fetch(new Request(new URL('/api/gpu-compat.json', request.url)));
    if (baseResp.ok) {
      const baseJson = await baseResp.json();
      baselineRows = Array.isArray(baseJson.rows) ? baseJson.rows : [];
    }
  }

  const [{ results: modelRows }, { results: configRows }] = await Promise.all([
    db.prepare('SELECT gpu_key, vendor, vendor_id, device_id, model, gpupv_samples, native_samples, total_samples, updated_at FROM gpu_models ORDER BY updated_at DESC LIMIT 500').all(),
    db.prepare('SELECT gpu_key, device_status, is_gpupv, present_adapter, driver_version, wddm, os_build, host_build, arch, directx, opengl, vulkan, decode, encode, compute, sample_count, last_seen_at FROM gpu_configs ORDER BY is_gpupv DESC, sample_count DESC, last_seen_at DESC LIMIT 5000').all(),
  ]);

  const configsByKey = new Map();
  for (const cfg of configRows || []) {
    if (!configsByKey.has(cfg.gpu_key)) configsByKey.set(cfg.gpu_key, []);
    configsByKey.get(cfg.gpu_key).push(toConfigEntry(cfg));
  }

  const mergedByKey = new Map();
  for (const row of baselineRows) {
    const key = String(row.id || '').toLowerCase();
    if (key) mergedByKey.set(key, row);
  }

  for (const row of modelRows || []) {
    const key = String(row.gpu_key || '').toLowerCase();
    const existing = mergedByKey.get(key);
    const liveConfigs = configsByKey.get(row.gpu_key) || [];
    const updatedIso = new Date(Number(row.updated_at || 0) * 1000).toISOString();
    mergedByKey.set(key, {
      id: row.gpu_key,
      vendor: row.vendor,
      hardware_id: `${row.vendor_id}:${row.device_id}`,
      model: row.model,
      gpupv_samples: Number(row.gpupv_samples || 0),
      native_samples: Number(row.native_samples || 0),
      samples: Number(row.total_samples || 0),
      last_reported_at: updatedIso,
      recent_reports: liveConfigs.length > 0 ? liveConfigs : (existing?.recent_reports || []),
    });
  }

  const rows = Array.from(mergedByKey.values());
  const totalReports = rows.reduce((sum, r) => sum + Number(r.samples || 0), 0);
  const payload = {
    schema_version: 4,
    source: 'live-d1',
    updated_at: new Date().toISOString(),
    total_reports: totalReports,
    rows,
  };
  return jsonResponse(payload, 200, {
    'Cache-Control': 'public, max-age=300, stale-while-revalidate=3600',
  });
}

async function handleGpuReportPost(request, env) {
  if (request.method === 'OPTIONS') {
    return new Response(null, { status: 204, headers: { Allow: 'POST, OPTIONS' } });
  }
  if (request.method !== 'POST') {
    return new Response(null, { status: 405, headers: { Allow: 'POST, OPTIONS' } });
  }

  let body;
  try {
    body = await request.json();
  } catch {
    return jsonResponse({ status: 'error', message: 'Invalid JSON payload' }, 400);
  }

  const vendor = String(body?.vendor || '').trim().slice(0, 48);
  let vendorId = String(body?.vendorId || '').trim().toUpperCase().slice(0, 8);
  let deviceId = String(body?.deviceId || '').trim().toUpperCase().slice(0, 8);
  const model = String(body?.model || '').trim().slice(0, 120);
  const isGpuPv = Boolean(body?.isGpuPv);
  const deviceStatus = Number.isFinite(Number(body?.deviceStatus)) ? Math.max(0, Math.min(999, Math.trunc(Number(body.deviceStatus)))) : 0;
  const presentAdapter = String(body?.presentAdapter || '').trim().slice(0, 120) || 'Headless';
  const driverVersion = String(body?.driverVersion || '').trim().slice(0, 48);
  const wddm = String(body?.wddm || '').trim().slice(0, 16);
  const osBuild = String(body?.osBuild || '').trim().slice(0, 32);
  const hostBuild = isGpuPv ? String(body?.hostOsBuild || '').trim().slice(0, 32) : '';
  const arch = String(body?.arch || '').trim().slice(0, 24);

  if (!vendor || !model) {
    return jsonResponse({ status: 'error', message: 'Missing GPU vendor or model' }, 400);
  }
  if (BLACKLISTED_MODEL_RE.test(model)) {
    return jsonResponse({ status: 'rejected', message: 'Virtual or software adapter ignored' }, 422);
  }
  if (vendorId === '1414' && deviceId === '008E' && isGpuPv) {
    // Strip GPU-PV paravirtualized bus ID on Code 43 WMI fallback so cards never collide on pci-1414-008e
    vendorId = '';
    deviceId = '';
  } else if (vendorId && BLACKLISTED_VENDOR_IDS.has(vendorId)) {
    return jsonResponse({ status: 'rejected', message: 'Virtual or software adapter ignored' }, 422);
  }
  const cap = body?.capabilities || {};
  if (cap?.compute?.cuda === true && vendorId !== '10DE' && !/nvidia/i.test(vendor)) {
    return jsonResponse({ status: 'rejected', message: 'Consistency check failed' }, 422);
  }

  const directx = String(cap?.directx?.summary || '').trim().slice(0, 32) || '无';
  const opengl = cap?.opengl?.state === 'unknown'
    ? '—'
    : (cap?.opengl?.supported && cap?.opengl?.version ? String(cap.opengl.version).trim().slice(0, 24) : '无');
  const vulkan = cap?.vulkan?.supported && cap?.vulkan?.apiVersion ? String(cap.vulkan.apiVersion).trim().slice(0, 24) : '无';
  const decode = canonicalJoin(cap?.decode?.codecs, DECODE_ORDER).slice(0, 120);
  const encode = canonicalJoin(cap?.encode?.codecs, ENCODE_ORDER).slice(0, 120);
  const compute = canonicalJoin(cap?.compute?.list, COMPUTE_ORDER).slice(0, 80);

  const db = env.GPU_COMPAT_DB;
  if (!db) {
    return jsonResponse({ status: 'accepted_dry_run', message: 'D1 database not bound, validation passed' }, 202, {
      'Cache-Control': 'no-store',
    });
  }

  const clientIp = request.headers.get('CF-Connecting-IP') || '0.0.0.0';
  const ipHash = (await sha256Hex(`exhyperv-gpu:${clientIp}`)).slice(0, 32);
  const nowSec = Math.floor(Date.now() / 1000);
  let gpuKey = normalizeGpuKey(vendorId, deviceId, vendor, model);

  // Reverse-lookup real PCI gpu_key when Code 43 GPU-PV fallback has no vendorId/deviceId
  if ((!vendorId || !deviceId) && isGpuPv) {
    const { results: candidates } = await db
      .prepare('SELECT gpu_key, vendor_id, device_id, model FROM gpu_models WHERE LOWER(vendor) = LOWER(?) LIMIT 200')
      .bind(vendor)
      .all();
    const targetNorm = normalizeModelComparable(model);
    const matched = (candidates || []).find((c) => normalizeModelComparable(c.model) === targetNorm);
    if (matched) {
      gpuKey = matched.gpu_key;
      vendorId = matched.vendor_id || vendorId;
      deviceId = matched.device_id || deviceId;
    }
  }
  const configHash = (await sha256Hex(JSON.stringify([
    deviceStatus,
    isGpuPv ? 1 : 0,
    presentAdapter,
    wddm,
    extractMajorBuild(osBuild),
    extractMajorBuild(hostBuild),
    arch,
    directx,
    opengl,
    extractMajorMinor(vulkan),
    decode,
    encode,
    compute,
  ]))).slice(0, 24);

  const rateRow = await db
    .prepare('SELECT COUNT(*) AS cnt FROM gpu_reports WHERE ip_hash = ? AND created_at > ?')
    .bind(ipHash, nowSec - RATE_LIMIT_WINDOW_SEC)
    .first();
  if ((rateRow?.cnt || 0) >= RATE_LIMIT_MAX_PER_HOUR) {
    return jsonResponse({ status: 'rate_limited', message: 'Rate limit exceeded, try again later' }, 429, {
      'Cache-Control': 'no-store',
    });
  }

  const reportId = crypto.randomUUID();
  await db
    .prepare(`
      INSERT INTO gpu_reports (
        id, gpu_key, config_hash, vendor, vendor_id, device_id, model,
        device_status, is_gpupv, present_adapter, driver_version, wddm,
        os_build, host_build, arch, directx, opengl, vulkan, decode, encode, compute,
        ip_hash, created_at
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(ip_hash, gpu_key, config_hash) DO UPDATE SET
        model = excluded.model,
        created_at = excluded.created_at
    `)
    .bind(
      reportId, gpuKey, configHash, vendor, vendorId, deviceId, model,
      deviceStatus, isGpuPv ? 1 : 0, presentAdapter, driverVersion, wddm,
      osBuild, hostBuild, arch, directx, opengl, vulkan, decode, encode, compute,
      ipHash, nowSec,
    )
    .run();

  const cfgCountRow = await db
    .prepare('SELECT COUNT(*) AS cnt, MAX(created_at) AS last_ts FROM gpu_reports WHERE gpu_key = ? AND config_hash = ?')
    .bind(gpuKey, configHash)
    .first();

  await db
    .prepare(`
      INSERT INTO gpu_configs (
        gpu_key, config_hash, device_status, is_gpupv, present_adapter, driver_version, wddm,
        os_build, host_build, arch, directx, opengl, vulkan, decode, encode, compute,
        sample_count, last_seen_at
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(gpu_key, config_hash) DO UPDATE SET
        driver_version = CASE WHEN excluded.driver_version != '' THEN excluded.driver_version ELSE gpu_configs.driver_version END,
        os_build = CASE WHEN excluded.os_build != '' THEN excluded.os_build ELSE gpu_configs.os_build END,
        host_build = CASE WHEN excluded.host_build != '' THEN excluded.host_build ELSE gpu_configs.host_build END,
        vulkan = CASE WHEN excluded.vulkan != '' THEN excluded.vulkan ELSE gpu_configs.vulkan END,
        sample_count = excluded.sample_count,
        last_seen_at = excluded.last_seen_at
    `)
    .bind(
      gpuKey, configHash, deviceStatus, isGpuPv ? 1 : 0, presentAdapter, driverVersion, wddm,
      osBuild, hostBuild, arch, directx, opengl, vulkan, decode, encode, compute,
      Number(cfgCountRow?.cnt || 1), Number(cfgCountRow?.last_ts || nowSec),
    )
    .run();

  const modelStats = await db
    .prepare(`
      SELECT
        SUM(CASE WHEN is_gpupv = 1 THEN sample_count ELSE 0 END) AS gpupv_cnt,
        SUM(CASE WHEN is_gpupv = 0 THEN sample_count ELSE 0 END) AS native_cnt,
        SUM(sample_count) AS total_cnt,
        MAX(last_seen_at) AS last_ts
      FROM gpu_configs
      WHERE gpu_key = ?
    `)
    .bind(gpuKey)
    .first();

  await db
    .prepare(`
      INSERT INTO gpu_models (
        gpu_key, vendor, vendor_id, device_id, model, gpupv_samples, native_samples, total_samples, updated_at
      ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?)
      ON CONFLICT(gpu_key) DO UPDATE SET
        vendor = excluded.vendor,
        model = excluded.model,
        gpupv_samples = excluded.gpupv_samples,
        native_samples = excluded.native_samples,
        total_samples = excluded.total_samples,
        updated_at = excluded.updated_at
    `)
    .bind(
      gpuKey, vendor, vendorId, deviceId, model,
      Number(modelStats?.gpupv_cnt || 0),
      Number(modelStats?.native_cnt || 0),
      Number(modelStats?.total_cnt || 1),
      Number(modelStats?.last_ts || nowSec),
    )
    .run();

  return jsonResponse({
    status: 'ok',
    gpuKey,
    configHash,
    samples: Number(modelStats?.total_cnt || 1),
  }, 200, {
    'Cache-Control': 'no-store',
  });
}

async function serveSurvivalcraftDigest(env) {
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

  return new Response(`${toHex(hash)}\n`, {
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

export default {
  async fetch(request, env) {
    const { pathname } = new URL(request.url);
    try {
      if (pathname === '/api/gpu-compat.json') {
        return await handleGpuCompatGet(request, env);
      } else if (pathname === '/api/gpu-report') {
        return await handleGpuReportPost(request, env);
      } else if (pathname === '/packages/survivalcraft-api.wow') {
        const response = await serveSurvivalcraftPackage(request, env);
        if (response) return response;
      } else if (pathname === '/packages/survivalcraft-api.sha256') {
        if (request.method !== 'GET' && request.method !== 'HEAD') {
          return new Response(null, { status: 405, headers: { Allow: 'GET, HEAD' } });
        }
        const response = await serveSurvivalcraftDigest(env);
        if (response) {
          return request.method === 'HEAD'
            ? new Response(null, { status: response.status, headers: response.headers })
            : response;
        }
      }
    } catch (error) {
      console.error(
        JSON.stringify({
          message: 'Failed to serve R2 package asset',
          path: pathname,
          method: request.method,
          error: error instanceof Error ? error.message : String(error),
        }),
      );
      return new Response('Upstream storage error\n', { status: 502, headers: { 'Cache-Control': 'no-store' } });
    }

    if (env.ASSETS) {
      return env.ASSETS.fetch(request);
    }
    return new Response('Not Found\n', { status: 404 });
  },
};
