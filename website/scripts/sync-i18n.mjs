import { execFileSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath, pathToFileURL } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
export const WEBSITE_ROOT = path.resolve(__dirname, '..');
export const REPO_ROOT = path.resolve(WEBSITE_ROOT, '..');
export const WOW_ROOT = path.join(REPO_ROOT, 'src', 'ExHyperV.WoW');
export const I18N_EN_PATH = path.join(WOW_ROOT, 'scripts', 'i18n-en.js');
export const I18N_CORE_PATH = path.join(WOW_ROOT, 'scripts', 'i18n-core.g.js');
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

const CJK_RE = /[\u3400-\u9FFF]/;
const FORBIDDEN_PUNCT_RE = /[\u003b\uff1b\u00b7]/;
const EXCLUDED_FILES = new Set(['i18n-en.js', 'i18n-core.g.js', 'fluent-glyph-fallback.js']);

function compareCodeUnit(a, b) {
  return a < b ? -1 : a > b ? 1 : 0;
}

function walkFiles(dir, predicate, out = []) {
  if (!existsSync(dir)) return out;
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name === 'node_modules' || entry.name === '.cache') continue;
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
    if (!/\.(js|astro|ts|html)$/i.test(f)) return false;
    return !EXCLUDED_FILES.has(path.basename(f));
  }).sort(compareCodeUnit);

  const keyFiles = new Map();
  const recordKey = (key, filePath) => {
    if (typeof key !== 'string' || !CJK_RE.test(key)) return;
    if (!keyFiles.has(key)) keyFiles.set(key, new Set());
    keyFiles.get(key).add(path.relative(wowRoot, filePath).replace(/\\/g, '/'));
  };

  const callStartRe = /(?<![.\w$])(?:t|tf|tk)\(\s*/g;
  const attrRe = /data-i18n(?:-[\w-]+)?\s*=\s*(?:"([^"]*)"|'([^']*)')/g;

  for (const filePath of files) {
    const raw = readFileSync(filePath, 'utf8');
    const src = stripCommentsForScan(raw, /\.(?:astro|html)$/.test(filePath));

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

function readExport(source, exportName) {
  const body = source.match(new RegExp(`^export const ${exportName} = Object\\.freeze\\(\\{\\r?\\n([\\s\\S]*?)^\\}\\);`, 'm'));
  if (!body) throw new Error(`Missing ${exportName} declaration`);

  const entries = new Map();
  for (const row of body[1].split(/\r?\n/)) {
    const line = row.trim();
    if (!line || line.startsWith('//')) continue;
    const pair = line.match(/^("(?:\\.|[^"\\])*")\s*:\s*("(?:\\.|[^"\\])*"),?$/);
    if (!pair) throw new Error(`Invalid entry in ${exportName}`);
    const key = JSON.parse(pair[1]);
    const value = JSON.parse(pair[2]);
    if (entries.has(key)) throw new Error(`Duplicate key ${JSON.stringify(key)} in ${exportName}`);
    entries.set(key, value);
  }
  return entries;
}

export async function runI18nSync() {
  const coreSource = readFileSync(I18N_CORE_PATH, 'utf8');
  const core = readExport(coreSource, 'CORE_EN_DICT');
  const wowOnly = readExport(readFileSync(I18N_EN_PATH, 'utf8'), 'WOW_ONLY_EN_DICT');
  const autonym = JSON.parse(coreSource.match(/^export const WOW_ZH_LANGUAGE_AUTONYM = ("[^"\r\n]+");$/m)?.[1] ?? 'null');
  const resx = loadResxDictionary();
  const overrides = loadWowOverrides();
  const { filesScanned, keyFiles } = scanWowCjkKeys();
  const errors = [];
  const { EN_DICT } = await import(pathToFileURL(I18N_EN_PATH).href);

  for (const key of wowOnly.keys()) {
    if (core.has(key) || resx.has(key) || Object.hasOwn(overrides, key)) {
      errors.push(`Shared key in WOW_ONLY_EN_DICT: ${JSON.stringify(key)}`);
    }
  }
  for (const [key, value] of core) {
    const expected = Object.hasOwn(overrides, key) ? overrides[key] : resx.get(key)?.en;
    if (value !== expected) errors.push(`Outdated shared WoW translation for ${JSON.stringify(key)}`);
  }
  for (const key of Object.keys(overrides)) {
    if (!core.has(key)) errors.push(`Missing WoW override for ${JSON.stringify(key)}`);
  }
  if (!autonym || resx.get(autonym)?.en !== autonym || !CJK_RE.test(autonym)
    || FORBIDDEN_PUNCT_RE.test(autonym) || core.has(autonym) || wowOnly.has(autonym)) {
    errors.push('Invalid native Chinese language name');
  }
  const expectedRuntime = new Map([...core, ...wowOnly, [autonym, autonym]]);
  if (!Object.isFrozen(EN_DICT) || Object.keys(EN_DICT).length !== expectedRuntime.size
    || [...expectedRuntime].some(([key, value]) => !Object.hasOwn(EN_DICT, key) || EN_DICT[key] !== value)) {
    errors.push('EN_DICT must expose the complete WoW runtime dictionary');
  }

  for (const [key, value] of [...core, ...wowOnly]) {
    if (typeof value !== 'string' || !value.trim()) {
      errors.push(`Empty translation for ${JSON.stringify(key)}`);
      continue;
    }
    if (FORBIDDEN_PUNCT_RE.test(key) || FORBIDDEN_PUNCT_RE.test(value)) {
      errors.push(`Forbidden punctuation for ${JSON.stringify(key)}`);
    }
    if (CJK_RE.test(value)) errors.push(`CJK character in English translation for ${JSON.stringify(key)}`);
    if (getPlaceholders(key).join(',') !== getPlaceholders(value).join(',')) {
      errors.push(`Placeholder mismatch for ${JSON.stringify(key)}`);
    }
  }

  const missing = [];
  let matchedFromResx = 0;
  let matchedFromOverrides = 0;
  for (const [key, files] of keyFiles) {
    if (core.has(key)) {
      if (Object.hasOwn(overrides, key)) matchedFromOverrides++;
      else matchedFromResx++;
    } else if (resx.has(key) && key !== autonym) {
      errors.push(`Missing shared WoW translation for ${JSON.stringify(key)}. Run Generator --write.`);
    } else if (!wowOnly.has(key) && key !== autonym) {
      missing.push({ key, files: [...files].sort(compareCodeUnit) });
    }
  }

  return {
    ok: missing.length === 0 && errors.length === 0,
    filesScanned,
    totalScannedKeys: keyFiles.size,
    totalDictKeys: core.size + wowOnly.size + 1,
    matchedFromResx,
    matchedFromOverrides,
    missing,
    errors
  };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const args = process.argv.slice(2);
  if (args.length > 1 || args.some(arg => arg !== '--write' && arg !== '--check')) {
    throw new Error('Usage: node website/scripts/sync-i18n.mjs [--write | --check]');
  }
  if (!args.includes('--check')) {
    execFileSync('dotnet', ['run', '--project', 'src/ExHyperV.Core/Contracts/Generator', '--configuration', 'Release',
      '-p:RestoreLockedMode=true', '--', '--write'], { cwd: REPO_ROOT, stdio: 'inherit' });
  }
  const result = await runI18nSync();
  if (result.ok) {
    console.log(`[sync-i18n] OK: 100% coverage (files=${result.filesScanned}, scanned=${result.totalScannedKeys}, totalDict=${result.totalDictKeys})`);
  } else {
    for (const { key, files } of result.missing) console.error(`[sync-i18n] Missing ${JSON.stringify(key)} in ${files.join(', ')}`);
    for (const error of result.errors) console.error(`[sync-i18n] ${error}`);
    process.exitCode = 1;
  }
}
