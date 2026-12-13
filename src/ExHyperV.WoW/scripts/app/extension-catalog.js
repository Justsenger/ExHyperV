import config from '../../data/extension-catalog.js';

const maxBytes = 256 * 1024;

export function productPage(value, origins = config.productOrigins) {
  if (typeof value !== 'string' || value.length > 2048 || !/^https:\/\//i.test(value) || /[\s\\]/.test(value)) return null;
  try {
    const url = new URL(value);
    return !url.username && !url.password && origins.includes(url.origin) ? url.href : null;
  } catch { return null; }
}

export function parseCatalog(data, origins = config.productOrigins) {
  if (!Array.isArray(data?.modules) || data.modules.length > 128) throw new Error('Invalid extension catalog');
  const seen = new Set();
  const text = (value, max) => typeof value === 'string' && value.trim() && value.length <= max
    && !/[\u0000-\u001f\u007f\u202a-\u202e\u2066-\u2069<>]/.test(value);
  const modules = [];
  for (const item of data.modules) {
    if (typeof item?.slotId !== 'string' || !/^[a-z\d._-]{1,64}$/i.test(item.slotId)) continue;
    const slotId = item.slotId.toLowerCase();
    const pageUrl = productPage(item.pageUrl, origins);
    if (seen.has(slotId) || slotId.includes('..') || slotId === 'anonymous' || !pageUrl ||
        !text(item.name, 96) || !text(item.description, 320) || !text(item.version, 48)) continue;
    seen.add(slotId);
    modules.push({ slotId, pageUrl, version: item.version, name: item.name, description: item.description,
      nameEn: text(item.nameEn, 96) ? item.nameEn : item.name,
      descriptionEn: text(item.descriptionEn, 320) ? item.descriptionEn : item.description,
      icon: ['display', 'network', 'backup'].includes(item.icon) ? item.icon : 'extension' });
  }
  if (data.modules.length && !modules.length) throw new Error('No valid extension listings');
  return modules;
}

export function availableProducts(catalog, installed) {
  if (!Array.isArray(installed)) return [];
  const local = new Set(installed.map(m => m.slotId.toLowerCase()));
  return catalog.filter(item => !local.has(item.slotId));
}

async function readFeed(response) {
  if (!response.ok || !response.body || Number(response.headers.get('Content-Length')) > maxBytes) throw new Error();
  const reader = response.body.getReader();
  let size = 0, body = '';
  const decoder = new TextDecoder('utf-8', { fatal: true });
  try {
    while (true) {
      const { value, done } = await reader.read();
      if (done) break;
      size += value.byteLength;
      if (size > maxBytes) throw new Error();
      body += decoder.decode(value, { stream: true });
    }
    return JSON.parse(body + decoder.decode());
  } finally { await reader.cancel().catch(() => {}); }
}

export async function loadCatalog(signal, source = config.catalogUrl) {
  if (!source) return { status: 'disabled', modules: [] };
  const url = productPage(source);
  if (!url) return { status: 'failed', modules: [] };
  if (globalThis.navigator?.onLine === false) return { status: 'offline', modules: [] };
  try {
    const response = await fetch(url, { signal: AbortSignal.any([signal, AbortSignal.timeout(6000)]),
      credentials: 'omit', redirect: 'error', referrerPolicy: 'no-referrer', cache: 'no-store' });
    const modules = parseCatalog(await readFeed(response));
    return { status: 'ready', modules };
  } catch {
    return { status: 'failed', modules: [] };
  }
}
