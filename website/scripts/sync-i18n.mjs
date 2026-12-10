import { existsSync, readdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
export const WEBSITE_ROOT = path.resolve(__dirname, '..');
export const REPO_ROOT = path.resolve(WEBSITE_ROOT, '..');
export const WOW_ROOT = path.join(REPO_ROOT, 'src', 'ExHyperV.WoW');
export const I18N_EN_PATH = path.join(WOW_ROOT, 'scripts', 'i18n-en.js');
export const OVERRIDES_PATH = path.join(REPO_ROOT, 'src', 'ExHyperV.Core', 'Contracts', 'i18n-wow-overrides.json');

export const RESX_PAIRS = [
  {
    name: 'ExHyperV.App/Localization/Strings',
    zh: path.join(REPO_ROOT, 'src', 'ExHyperV.App', 'Localization', 'Strings.zh-CN.resx'),
    en: path.join(REPO_ROOT, 'src', 'ExHyperV.App', 'Localization', 'Strings.resx')
  },
  {
    name: 'ExHyperV.Core/Properties/Resources',
    zh: path.join(REPO_ROOT, 'src', 'ExHyperV.Core', 'Properties', 'Resources.zh-CN.resx'),
    en: path.join(REPO_ROOT, 'src', 'ExHyperV.Core', 'Properties', 'Resources.resx')
  },
  {
    name: 'ExHyperV.Core/Properties/RuntimeStrings',
    zh: path.join(REPO_ROOT, 'src', 'ExHyperV.Core', 'Properties', 'RuntimeStrings.zh-CN.resx'),
    en: path.join(REPO_ROOT, 'src', 'ExHyperV.Core', 'Properties', 'RuntimeStrings.resx')
  },
  {
    name: 'ExHyperV.Server/Localization/Strings',
    zh: path.join(REPO_ROOT, 'src', 'ExHyperV.Server', 'Localization', 'Strings.zh-CN.resx'),
    en: path.join(REPO_ROOT, 'src', 'ExHyperV.Server', 'Localization', 'Strings.resx')
  }
];

const SYNC_MARKER = '  // Auto-synced from .resx and i18n-wow-overrides.json (do not reorder manually)';
const CJK_RE = /[\u4E00-\u9FFF]/;
const FORBIDDEN_PUNCT_RE = /[\u003b\uff1b\u00b7]/;
const ALLOWED_CJK_VALUES = new Set(['简体中文']);
const EXCLUDED_FILES = new Set(['i18n-en.js', 'fluent-glyph-fallback.js']);

function compareCodeUnit(a, b) {
  return a < b ? -1 : a > b ? 1 : 0;
}

function walkFiles(dir, predicate, out = []) {
  if (!existsSync(dir)) return out;
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name === 'node_modules') continue;
      walkFiles(full, predicate, out);
    } else if (predicate(full)) {
      out.push(full);
    }
  }
  return out;
}

function unescapeXml(text) {
  return String(text)
    .replace(/&#x([0-9a-fA-F]+);/g, (_, hex) => String.fromCodePoint(parseInt(hex, 16)))
    .replace(/&#(\d+);/g, (_, dec) => String.fromCodePoint(parseInt(dec, 10)))
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'")
    .replace(/&amp;/g, '&');
}

function stripXmlEntities(text) {
  return String(text ?? '').replace(/&(?:#x[0-9a-fA-F]+|#\d+|[a-zA-Z]+);/g, '');
}

function isAllowedPunctuationException(text) {
  if (/\*\.[a-z0-9]+;/i.test(text)) return true;
  if (/;q=0\.\d/i.test(text)) return true;
  return false;
}

function hasForbiddenPunctuation(text) {
  const scrubbed = stripXmlEntities(text);
  if (isAllowedPunctuationException(scrubbed)) return false;
  return FORBIDDEN_PUNCT_RE.test(scrubbed);
}

function getPlaceholders(text) {
  return [...new Set([...String(text).matchAll(/\{(\d+)\}/g)].map((m) => m[1]))].sort(compareCodeUnit);
}

function parseResxFile(filePath) {
  const xml = readFileSync(filePath, 'utf8');
  const map = new Map();
  const re = /<data\s+[^>]*name="([^"]+)"[^>]*>[\s\S]*?<value>([\s\S]*?)<\/value>/g;
  let match;
  while ((match = re.exec(xml)) !== null) {
    map.set(match[1], unescapeXml(match[2]).replace(/\r\n/g, '\n'));
  }
  return map;
}

export function loadResxDictionary(pairs = RESX_PAIRS) {
  const dict = new Map();
  for (const pair of pairs) {
    if (!existsSync(pair.zh) || !existsSync(pair.en)) {
      throw new Error(`Missing .resx pair: ${pair.zh} / ${pair.en}`);
    }
    const zhMap = parseResxFile(pair.zh);
    const enMap = parseResxFile(pair.en);
    for (const [resKey, zhVal] of zhMap.entries()) {
      const enVal = enMap.get(resKey);
      if (zhVal && enVal && !dict.has(zhVal)) {
        dict.set(zhVal, { en: enVal, source: `${pair.name}#${resKey}` });
      }
    }
  }
  return dict;
}

export function loadWowOverrides(overridesPath = OVERRIDES_PATH) {
  if (!existsSync(overridesPath)) return {};
  const parsed = JSON.parse(readFileSync(overridesPath, 'utf8'));
  if (!parsed || typeof parsed !== 'object' || typeof parsed.overrides !== 'object' || Array.isArray(parsed.overrides)) {
    throw new Error(`Invalid override file schema: ${overridesPath}`);
  }
  return parsed.overrides;
}

function unescapeJsString(raw) {
  let out = '';
  for (let i = 0; i < raw.length; i += 1) {
    const ch = raw[i];
    if (ch === '\\' && i + 1 < raw.length) {
      const next = raw[i + 1];
      i += 1;
      if (next === 'n') out += '\n';
      else if (next === 'r') out += '\r';
      else if (next === 't') out += '\t';
      else if (next === 'b') out += '\b';
      else if (next === 'f') out += '\f';
      else if (next === 'v') out += '\v';
      else if (next === '0') out += '\0';
      else if (next === '\\') out += '\\';
      else if (next === "'") out += "'";
      else if (next === '"') out += '"';
      else if (next === '`') out += '`';
      else if (next === '\n') { /* line continuation */ }
      else if (next === '\r') {
        if (raw[i + 1] === '\n') i += 1;
      } else if (next === 'u' && raw[i + 1] === '{') {
        const end = raw.indexOf('}', i + 2);
        if (end !== -1) {
          out += String.fromCodePoint(parseInt(raw.slice(i + 2, end), 16));
          i = end;
        }
      } else if (next === 'u' && /^[0-9a-fA-F]{4}$/.test(raw.slice(i + 1, i + 5))) {
        out += String.fromCharCode(parseInt(raw.slice(i + 1, i + 5), 16));
        i += 4;
      } else if (next === 'x' && /^[0-9a-fA-F]{2}$/.test(raw.slice(i + 1, i + 3))) {
        out += String.fromCharCode(parseInt(raw.slice(i + 1, i + 3), 16));
        i += 2;
      } else {
        out += next;
      }
    } else {
      out += ch;
    }
  }
  return out;
}

function stripCommentsForScan(source, isAstro) {
  if (isAstro) {
    return source.replace(/<!--[\s\S]*?-->/g, '');
  }
  let out = '';
  let i = 0;
  const n = source.length;
  let state = 'code';
  while (i < n) {
    const ch = source[i];
    const next = i + 1 < n ? source[i + 1] : '';
    if (state === 'code') {
      if (ch === '/' && next === '/') {
        state = 'lc';
        out += '  ';
        i += 2;
      } else if (ch === '/' && next === '*') {
        state = 'bc';
        out += '  ';
        i += 2;
      } else if (ch === "'") {
        state = 'sq';
        out += ch;
        i += 1;
      } else if (ch === '"') {
        state = 'dq';
        out += ch;
        i += 1;
      } else if (ch === '`') {
        state = 'tpl';
        out += ch;
        i += 1;
      } else {
        out += ch;
        i += 1;
      }
    } else if (state === 'lc') {
      if (ch === '\n') {
        state = 'code';
        out += '\n';
      } else {
        out += ' ';
      }
      i += 1;
    } else if (state === 'bc') {
      if (ch === '*' && next === '/') {
        state = 'code';
        out += '  ';
        i += 2;
      } else {
        out += ch === '\n' ? '\n' : ' ';
        i += 1;
      }
    } else if (state === 'sq' || state === 'dq') {
      const q = state === 'sq' ? "'" : '"';
      if (ch === '\\' && i + 1 < n) {
        out += ch + next;
        i += 2;
      } else if (ch === q || ch === '\n') {
        state = 'code';
        out += ch;
        i += 1;
      } else {
        out += ch;
        i += 1;
      }
    } else if (state === 'tpl') {
      if (ch === '\\' && i + 1 < n) {
        out += ch + next;
        i += 2;
      } else if (ch === '`') {
        state = 'code';
        out += ch;
        i += 1;
      } else {
        out += ch;
        i += 1;
      }
    }
  }
  return out;
}

function readJsQuotedLiteral(text, startIdx) {
  const quote = text[startIdx];
  if (quote !== "'" && quote !== '"' && quote !== '`') return null;
  let i = startIdx + 1;
  while (i < text.length) {
    const ch = text[i];
    if (ch === '\\' && i + 1 < text.length) {
      i += 2;
      continue;
    }
    if (ch === quote) {
      const raw = text.slice(startIdx + 1, i);
      const isInterpolated = quote === '`' && raw.includes('${');
      return {
        endIdx: i + 1,
        value: isInterpolated ? null : unescapeJsString(raw)
      };
    }
    if (quote !== '`' && (ch === '\n' || ch === '\r')) {
      return null;
    }
    i += 1;
  }
  return null;
}

function extractFirstCallArg(source, startIdx) {
  let i = startIdx;
  let depth = 1;
  while (i < source.length && depth > 0) {
    const ch = source[i];
    if (ch === "'" || ch === '"' || ch === '`') {
      const lit = readJsQuotedLiteral(source, i);
      if (lit) {
        i = lit.endIdx;
        continue;
      }
    } else if (ch === '(' || ch === '[' || ch === '{') {
      depth += 1;
    } else if (ch === ')' || ch === ']' || ch === '}') {
      depth -= 1;
      if (depth === 0) return source.slice(startIdx, i);
    } else if (ch === ',' && depth === 1) {
      return source.slice(startIdx, i);
    }
    i += 1;
  }
  return null;
}

/**
 * Extracts static branch string literals from the first argument of t(...), tf(...), or tk(...).
 * Supports direct literals ('...'), template literals without ${...}, and top-level conditional
 * or fallback branches (`cond ? 'a' : 'b'`, `x || 'a'`, `x ?? 'a'`).
 */
function extractBranchLiterals(expr) {
  const trimmed = expr.trim();
  if (!trimmed) return [];

  const direct = readJsQuotedLiteral(trimmed, 0);
  if (direct && trimmed.slice(direct.endIdx).trim() === '') {
    return direct.value !== null ? [direct.value] : [];
  }

  const out = [];
  let i = 0;
  let depth = 0;
  let expectBranch = true;

  while (i < trimmed.length) {
    const ch = trimmed[i];
    const next = i + 1 < trimmed.length ? trimmed[i + 1] : '';

    if (/\s/.test(ch)) {
      i += 1;
      continue;
    }

    if (ch === "'" || ch === '"' || ch === '`') {
      const lit = readJsQuotedLiteral(trimmed, i);
      if (!lit) break;
      if (depth === 0 && expectBranch && lit.value !== null) {
        const after = trimmed.slice(lit.endIdx).trimStart();
        if (
          after === '' ||
          after.startsWith(':') ||
          after.startsWith('||') ||
          after.startsWith('??')
        ) {
          out.push(lit.value);
        }
      }
      expectBranch = false;
      i = lit.endIdx;
      continue;
    }

    if (ch === '(' || ch === '[' || ch === '{') {
      depth += 1;
      expectBranch = false;
      i += 1;
      continue;
    }
    if (ch === ')' || ch === ']' || ch === '}') {
      depth = Math.max(0, depth - 1);
      expectBranch = false;
      i += 1;
      continue;
    }

    if (depth === 0) {
      if ((ch === '?' && next === '?') || (ch === '|' && next === '|')) {
        expectBranch = true;
        i += 2;
        continue;
      }
      if ((ch === '?' && next !== '.') || ch === ':') {
        expectBranch = true;
        i += 1;
        continue;
      }
    }

    expectBranch = false;
    i += 1;
  }

  return out;
}

export function scanWowCjkKeys(wowRoot = WOW_ROOT) {
  const files = walkFiles(wowRoot, (f) => {
    if (!/\.(js|astro|ts)$/i.test(f)) return false;
    return !EXCLUDED_FILES.has(path.basename(f));
  }).sort(compareCodeUnit);

  const keyFiles = new Map();
  const recordKey = (key, filePath) => {
    if (typeof key !== 'string' || !CJK_RE.test(key)) return;
    if (!keyFiles.has(key)) keyFiles.set(key, new Set());
    keyFiles.get(key).add(path.relative(wowRoot, filePath).replace(/\\/g, '/'));
  };

  const callStartRe = /(?<![.\w$])(?:t|tf|tk)\(\s*/g;
  const attrRe = /data-i18n(?:-(?:title|placeholder|aria-label|aria))?\s*=\s*(?:"([^"]*)"|'([^']*)')/g;

  for (const filePath of files) {
    const raw = readFileSync(filePath, 'utf8');
    const src = stripCommentsForScan(raw, filePath.endsWith('.astro'));

    callStartRe.lastIndex = 0;
    let m;
    while ((m = callStartRe.exec(src)) !== null) {
      const arg = extractFirstCallArg(src, m.index + m[0].length);
      if (!arg) continue;
      for (const lit of extractBranchLiterals(arg)) {
        recordKey(lit, filePath);
      }
    }

    attrRe.lastIndex = 0;
    while ((m = attrRe.exec(src)) !== null) {
      const rawAttr = m[1] !== undefined ? m[1] : m[2];
      if (!rawAttr || rawAttr.includes('${')) continue;
      recordKey(unescapeXml(rawAttr).replace(/\r\n/g, '\n'), filePath);
    }
  }

  return { filesScanned: files.length, keyFiles };
}

function parseExistingI18nEn(filePath = I18N_EN_PATH) {
  const raw = readFileSync(filePath, 'utf8');
  const eol = raw.includes('\r\n') ? '\r\n' : '\n';
  const openToken = 'export const EN_DICT = Object.freeze({';
  const openIdx = raw.indexOf(openToken);
  if (openIdx === -1) {
    throw new Error(`Could not locate EN_DICT opening in ${filePath}`);
  }
  const closeIdx = raw.lastIndexOf('});');
  if (closeIdx === -1 || closeIdx <= openIdx) {
    throw new Error(`Could not locate EN_DICT closing in ${filePath}`);
  }

  const header = raw.slice(0, openIdx + openToken.length);
  const trailing = raw.slice(closeIdx + 3);
  const body = raw.slice(openIdx + openToken.length, closeIdx);
  const lines = body.split(/\r?\n/);

  const baseEntries = [];
  const syncedEntries = [];
  let inSyncedSection = false;
  const entryRe = /^\s*("(?:\\.|[^"\\])*")\s*:\s*("(?:\\.|[^"\\])*")\s*,?\s*$/;

  for (const line of lines) {
    const trimmed = line.trim();
    if (!trimmed) continue;
    if (trimmed === SYNC_MARKER.trim()) {
      inSyncedSection = true;
      continue;
    }
    if (trimmed.startsWith('//')) continue;
    const match = line.match(entryRe);
    if (!match) {
      throw new Error(`Unrecognized EN_DICT line in ${filePath}: ${line}`);
    }
    const key = JSON.parse(match[1]);
    const value = JSON.parse(match[2]);
    if (inSyncedSection) syncedEntries.push([key, value]);
    else baseEntries.push([key, value]);
  }

  return { raw, eol, header, trailing, baseEntries, syncedEntries };
}

function serializeI18nEn({ header, trailing, eol, baseEntries, syncedEntries }) {
  const lines = [header];
  const hasSynced = syncedEntries.length > 0;

  baseEntries.forEach(([k, v], idx) => {
    const comma = hasSynced || idx < baseEntries.length - 1 ? ',' : '';
    lines.push(`  ${JSON.stringify(k)}: ${JSON.stringify(v)}${comma}`);
  });

  if (hasSynced) {
    lines.push(SYNC_MARKER);
    syncedEntries.forEach(([k, v], idx) => {
      const comma = idx < syncedEntries.length - 1 ? ',' : '';
      lines.push(`  ${JSON.stringify(k)}: ${JSON.stringify(v)}${comma}`);
    });
  }

  return `${lines.join(eol)}${eol}});${trailing}`;
}

export function runI18nSync({
  write = false,
  wowRoot = WOW_ROOT,
  i18nEnPath = I18N_EN_PATH,
  overridesPath = OVERRIDES_PATH,
  resxPairs = RESX_PAIRS
} = {}) {
  const resxDict = loadResxDictionary(resxPairs);
  const overrides = loadWowOverrides(overridesPath);
  const { filesScanned, keyFiles } = scanWowCjkKeys(wowRoot);
  const existing = parseExistingI18nEn(i18nEnPath);

  const errors = [];

  // Validate overrides file entries directly
  for (const [k, v] of Object.entries(overrides)) {
    if (typeof v !== 'string' || v.length === 0) {
      errors.push(`Override value is empty for key ${JSON.stringify(k)}`);
      continue;
    }
    if (hasForbiddenPunctuation(k) || hasForbiddenPunctuation(v)) {
      errors.push(`Forbidden punctuation in i18n-wow-overrides.json: ${JSON.stringify(k)} => ${JSON.stringify(v)}`);
    }
  }

  const baseMap = new Map();
  const nextBaseEntries = [];
  for (const [k, v] of existing.baseEntries) {
    const nextVal = Object.prototype.hasOwnProperty.call(overrides, k) ? overrides[k] : v;
    baseMap.set(k, nextVal);
    nextBaseEntries.push([k, nextVal]);
  }

  const syncedKeySet = new Set();
  const missing = [];
  let matchedFromExisting = 0;
  let matchedFromResx = 0;
  let matchedFromOverrides = 0;

  const scannedKeys = [...keyFiles.keys()].sort(compareCodeUnit);
  for (const key of scannedKeys) {
    if (baseMap.has(key)) {
      matchedFromExisting += 1;
      continue;
    }
    if (Object.prototype.hasOwnProperty.call(overrides, key)) {
      syncedKeySet.add(key);
      matchedFromOverrides += 1;
      continue;
    }
    if (resxDict.has(key)) {
      syncedKeySet.add(key);
      matchedFromResx += 1;
      continue;
    }
    missing.push({ key, files: [...keyFiles.get(key)].sort(compareCodeUnit) });
  }

  // Keep every curated override reflected in EN_DICT deterministically
  for (const overrideKey of Object.keys(overrides)) {
    if (!baseMap.has(overrideKey)) {
      syncedKeySet.add(overrideKey);
    }
  }

  const nextSyncedEntries = [...syncedKeySet]
    .sort(compareCodeUnit)
    .map((key) => {
      if (Object.prototype.hasOwnProperty.call(overrides, key)) {
        return [key, overrides[key]];
      }
      return [key, resxDict.get(key).en];
    });

  // Validate every resulting dictionary entry
  const combinedEntries = [...nextBaseEntries, ...nextSyncedEntries];
  for (const [k, v] of combinedEntries) {
    if (typeof v !== 'string' || v.length === 0) {
      errors.push(`Empty translation for key ${JSON.stringify(k)}`);
      continue;
    }
    if (hasForbiddenPunctuation(k) || hasForbiddenPunctuation(v)) {
      errors.push(`Forbidden punctuation in EN_DICT: ${JSON.stringify(k)} => ${JSON.stringify(v)}`);
    }
    if (CJK_RE.test(v) && !ALLOWED_CJK_VALUES.has(v)) {
      errors.push(`CJK character leaked into English value: ${JSON.stringify(k)} => ${JSON.stringify(v)}`);
    }
    const pk = getPlaceholders(k).join(',');
    const pv = getPlaceholders(v).join(',');
    if (pk !== pv) {
      errors.push(`Placeholder mismatch (${pk} vs ${pv}): ${JSON.stringify(k)} => ${JSON.stringify(v)}`);
    }
  }

  const nextSource = serializeI18nEn({
    header: existing.header,
    trailing: existing.trailing,
    eol: existing.eol,
    baseEntries: nextBaseEntries,
    syncedEntries: nextSyncedEntries
  });

  const outOfSync = nextSource !== existing.raw;
  let wroteFile = false;

  if (write && outOfSync && missing.length === 0 && errors.length === 0) {
    writeFileSync(i18nEnPath, nextSource, 'utf8');
    wroteFile = true;
  } else if (write && outOfSync && missing.length > 0 && errors.length === 0) {
    // Still sync resolvable keys before reporting remaining missing keys
    writeFileSync(i18nEnPath, nextSource, 'utf8');
    wroteFile = true;
  }

  const ok = missing.length === 0 && errors.length === 0 && (write || !outOfSync);
  return {
    ok,
    wroteFile,
    outOfSync: write ? false : outOfSync,
    filesScanned,
    resxEntries: resxDict.size,
    overrideEntries: Object.keys(overrides).length,
    totalScannedKeys: scannedKeys.length,
    totalDictKeys: combinedEntries.length,
    baseDictKeys: nextBaseEntries.length,
    syncedDictKeys: nextSyncedEntries.length,
    matchedFromExisting,
    matchedFromResx,
    matchedFromOverrides,
    missing,
    errors
  };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const checkOnly = process.argv.includes('--check');
  const write = !checkOnly;
  const res = runI18nSync({ write });

  if (res.wroteFile) {
    console.log(`[sync-i18n] Updated src/ExHyperV.WoW/scripts/i18n-en.js (${res.totalDictKeys} total entries, ${res.syncedDictKeys} auto-synced).`);
  }

  if (res.ok) {
    console.log(
      `[sync-i18n] OK: 100% coverage (files=${res.filesScanned}, scanned=${res.totalScannedKeys}, existing=${res.matchedFromExisting}, resx=${res.matchedFromResx}, overrides=${res.matchedFromOverrides}, missing=0, totalDict=${res.totalDictKeys}).`
    );
  } else {
    if (res.missing.length > 0) {
      console.error(`[sync-i18n] FAIL: ${res.missing.length} missing static CJK key(s):`);
      for (const item of res.missing) {
        console.error(`  - ${JSON.stringify(item.key)} (${item.files.join(', ')})`);
      }
    }
    if (res.errors.length > 0) {
      console.error(`[sync-i18n] FAIL: ${res.errors.length} validation error(s):`);
      for (const err of res.errors) {
        console.error(`  - ${err}`);
      }
    }
    if (res.outOfSync) {
      console.error('[sync-i18n] FAIL: src/ExHyperV.WoW/scripts/i18n-en.js is out of sync. Run `node website/scripts/sync-i18n.mjs --write`.');
    }
    process.exitCode = 1;
  }
}
