import { existsSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
export const WEBSITE_ROOT = path.resolve(__dirname, '..');
export const REPO_ROOT = path.resolve(WEBSITE_ROOT, '..');
export const TOKENS_JSON_PATH = path.join(REPO_ROOT, 'src', 'ExHyperV.Core', 'Contracts', 'Tokens.json');
export const STYLES_XAML_PATH = path.join(REPO_ROOT, 'src', 'ExHyperV.App', 'Assets', 'Styles.xaml');
export const WOW_CSS_ENTRY_PATH = path.join(REPO_ROOT, 'src', 'ExHyperV.WoW', 'styles', 'ui-design.css');
export const WOW_TOKENS_CSS_PATH = path.join(REPO_ROOT, 'src', 'ExHyperV.WoW', 'styles', 'ui-design', '01-tokens-shell.css');

const VALID_GLYPH_FONTS = new Set(['SegoeFluent', 'FluentSystem', 'FluentSystemFilled']);
const FORBIDDEN_PUNCT_RE = /[\u003b\uff1b\u00b7]/;

// Standard WinUI 3 built-in theme brushes (used when Styles.xaml does not explicitly override a key).
const BUILTIN_WINUI_BRUSHES = {
  dark: {
    TextFillColorPrimaryBrush: '#FFFFFFFF',
    TextFillColorSecondaryBrush: '#C7FFFFFF',
    TextFillColorTertiaryBrush: '#8AFFFFFF',
    TextFillColorDisabledBrush: '#5CFFFFFF',
    ControlFillColorDefaultBrush: '#0FFFFFFF',
    ControlFillColorSecondaryBrush: '#15FFFFFF',
    ControlFillColorTertiaryBrush: '#08FFFFFF',
    ControlFillColorDisabledBrush: '#0BFFFFFF',
    ControlStrokeColorDefaultBrush: '#16FFFFFF',
    CardBackgroundFillColorDefaultBrush: '#0DFFFFFF',
    CardBackgroundFillColorSecondaryBrush: '#08FFFFFF',
    CardStrokeColorDefaultBrush: '#2E000000',
    DividerStrokeColorDefaultBrush: '#14FFFFFF',
    SubtleFillColorSecondaryBrush: '#0FFFFFFF',
    SubtleFillColorTertiaryBrush: '#0AFFFFFF',
    LayerFillColorDefaultBrush: '#4C3A3A3A',
    SolidBackgroundFillColorTertiaryBrush: '#FF282828',
    SolidBackgroundFillColorQuarternaryBrush: '#FF2C2C2C',
    SystemFillColorSuccessBrush: '#FF6CCB5F',
    SystemFillColorCautionBrush: '#FFFCE100',
    SystemFillColorCriticalBrush: '#FFFF99A4',
    SystemFillColorAttentionBackgroundBrush: '#0DFFFFFF',
    SystemFillColorCautionBackgroundBrush: '#D9433519',
    SystemFillColorCriticalBackgroundBrush: '#D9442726',
    SystemFillColorSuccessBackgroundBrush: '#EB183A24',
    AccentFillColorDefaultBrush: '#FF4CC2FF',
    AccentTextFillColorPrimaryBrush: '#FF4CC2FF'
  },
  light: {
    TextFillColorPrimaryBrush: '#E4000000',
    TextFillColorSecondaryBrush: '#9E000000',
    TextFillColorTertiaryBrush: '#72000000',
    TextFillColorDisabledBrush: '#5C000000',
    ControlFillColorDefaultBrush: '#B3FFFFFF',
    ControlFillColorSecondaryBrush: '#80F9F9F9',
    ControlFillColorTertiaryBrush: '#4DF9F9F9',
    ControlFillColorDisabledBrush: '#4DF9F9F9',
    ControlStrokeColorDefaultBrush: '#0F000000',
    CardBackgroundFillColorDefaultBrush: '#B3FFFFFF',
    CardBackgroundFillColorSecondaryBrush: '#80F6F6F6',
    CardStrokeColorDefaultBrush: '#0F000000',
    DividerStrokeColorDefaultBrush: '#14000000',
    SubtleFillColorSecondaryBrush: '#09000000',
    SubtleFillColorTertiaryBrush: '#06000000',
    LayerFillColorDefaultBrush: '#80FFFFFF',
    SolidBackgroundFillColorTertiaryBrush: '#FFF9F9F9',
    SolidBackgroundFillColorQuarternaryBrush: '#FFF3F3F3',
    SystemFillColorSuccessBrush: '#FF0F7B0F',
    SystemFillColorCautionBrush: '#FF9D5D00',
    SystemFillColorCriticalBrush: '#FFC42B1C',
    SystemFillColorAttentionBackgroundBrush: '#E6F6F6F6',
    SystemFillColorCautionBackgroundBrush: '#FFFFF4CE',
    SystemFillColorCriticalBackgroundBrush: '#FFFDE7E9',
    SystemFillColorSuccessBackgroundBrush: '#FFDFF6DD',
    AccentFillColorDefaultBrush: '#FF0067C0',
    AccentTextFillColorPrimaryBrush: '#FF0067C0'
  }
};

export function parseColorToArgb(input) {
  if (!input || typeof input !== 'string') return null;
  const s = input.trim();
  if (!s || s === 'transparent' || s === 'none') return null;

  if (s.startsWith('#')) {
    const hex = s.slice(1);
    if (hex.length === 3 && /^[0-9A-Fa-f]{3}$/.test(hex)) {
      return {
        a: 255,
        r: parseInt(hex[0] + hex[0], 16),
        g: parseInt(hex[1] + hex[1], 16),
        b: parseInt(hex[2] + hex[2], 16)
      };
    }
    if (hex.length === 6 && /^[0-9A-Fa-f]{6}$/.test(hex)) {
      return {
        a: 255,
        r: parseInt(hex.slice(0, 2), 16),
        g: parseInt(hex.slice(2, 4), 16),
        b: parseInt(hex.slice(4, 6), 16)
      };
    }
    if (hex.length === 8 && /^[0-9A-Fa-f]{8}$/.test(hex)) {
      const a = parseInt(hex.slice(0, 2), 16);
      if (a === 0) return null;
      return {
        a,
        r: parseInt(hex.slice(2, 4), 16),
        g: parseInt(hex.slice(4, 6), 16),
        b: parseInt(hex.slice(6, 8), 16)
      };
    }
    return null;
  }

  const rgbaMatch = s.match(/^rgba?\(\s*([\d.]+)\s*,\s*([\d.]+)\s*,\s*([\d.]+)(?:\s*[,/]\s*([\d.]+))?\s*\)$/i);
  if (rgbaMatch) {
    const r = Math.round(Number(rgbaMatch[1]));
    const g = Math.round(Number(rgbaMatch[2]));
    const b = Math.round(Number(rgbaMatch[3]));
    const alphaFloat = rgbaMatch[4] !== undefined ? Number(rgbaMatch[4]) : 1;
    const a = Math.round(Math.max(0, Math.min(1, alphaFloat)) * 255);
    if (a === 0) return null;
    return { a, r, g, b };
  }
  return null;
}

export function formatArgbHex(c) {
  if (!c || c.a <= 0) return null;
  const h = (n) => Math.max(0, Math.min(255, Math.round(n))).toString(16).padStart(2, '0').toUpperCase();
  return `#${h(c.a)}${h(c.r)}${h(c.g)}${h(c.b)}`;
}

export function argbHexToCss(argbHex) {
  const c = parseColorToArgb(argbHex);
  if (!c) {
    throw new Error(`Invalid ARGB hex color: ${argbHex}`);
  }
  const h = (n) => n.toString(16).padStart(2, '0').toUpperCase();
  if (c.a === 255) {
    return `#${h(c.r)}${h(c.g)}${h(c.b)}`;
  }
  const alpha = Number((c.a / 255).toFixed(4));
  if (Math.round(alpha * 255) !== c.a) {
    throw new Error(`Alpha rounding mismatch for ${argbHex}: ${alpha}`);
  }
  return `rgba(${c.r}, ${c.g}, ${c.b}, ${alpha})`;
}

export function loadDesignTokens(tokensPath = TOKENS_JSON_PATH) {
  return JSON.parse(readFileSync(tokensPath, 'utf8'));
}

export function loadExplicitXamlBrushes(xamlPath = STYLES_XAML_PATH) {
  const xml = readFileSync(xamlPath, 'utf8');
  const extractDict = (dictKey) => {
    const startRe = new RegExp(`<ResourceDictionary\\s+x:Key="${dictKey}"\\s*>`, 'i');
    const m = startRe.exec(xml);
    if (!m) return {};
    const startIdx = m.index + m[0].length;
    const endIdx = xml.indexOf('</ResourceDictionary>', startIdx);
    const block = xml.slice(startIdx, endIdx > startIdx ? endIdx : undefined);
    const brushes = {};
    const itemRe = /<SolidColorBrush\s+x:Key="([^"]+)"\s+Color="(#?[0-9A-Fa-f]{6,8})"\s*\/>/g;
    let match;
    while ((match = itemRe.exec(block)) !== null) {
      const parsed = parseColorToArgb(match[2].startsWith('#') ? match[2] : `#${match[2]}`);
      if (parsed) brushes[match[1]] = formatArgbHex(parsed);
    }
    return brushes;
  };
  return {
    dark: extractDict('Default'),
    light: extractDict('Light')
  };
}

export function expandCssImports(cssPath = WOW_CSS_ENTRY_PATH, visited = new Set()) {
  const resolved = path.resolve(cssPath);
  if (visited.has(resolved)) return '';
  visited.add(resolved);

  const raw = readFileSync(resolved, 'utf8');
  const dir = path.dirname(resolved);
  return raw.replace(
    /@import\s+(?:url\(\s*)?(['"])([^'"]+)\1\s*\)?\s*([^;]*);/g,
    (full, _quote, target, media) => {
      if (/^(?:https?:)?\/\//i.test(target) || target.startsWith('/') || media.trim().length > 0) {
        return full;
      }
      const childPath = path.resolve(dir, target);
      if (!existsSync(childPath)) {
        throw new Error(`Missing CSS @import target "${target}" referenced by ${resolved}`);
      }
      return expandCssImports(childPath, visited);
    }
  );
}

function classifyThemeSelector(rawSelector) {
  const cleaned = rawSelector.replace(/\/\*[\s\S]*?\*\//g, '').trim();
  if (!cleaned || cleaned.startsWith('@')) return null;
  const parts = cleaned.split(',').map((part) => part.trim().replace(/\s+/g, ' '));
  let isDark = false;
  let isLight = false;
  for (const part of parts) {
    if (part === '.winui-window') isDark = true;
    else if (/^\.winui-window\[data-theme=(['"])light\1\]$/.test(part)) isLight = true;
  }
  if (isLight) return 'light';
  if (isDark) return 'dark';
  return null;
}

function findThemeRuleBlocks(css) {
  const blocks = { dark: [], light: [] };
  const n = css.length;
  let i = 0;
  let depth = 0;
  let headerStart = 0;
  let activeTheme = null;
  let activeOpenBrace = -1;

  while (i < n) {
    const ch = css[i];
    const next = i + 1 < n ? css[i + 1] : '';

    if (ch === '/' && next === '*') {
      const endComment = css.indexOf('*/', i + 2);
      i = endComment === -1 ? n : endComment + 2;
      continue;
    }
    if (ch === '"' || ch === "'") {
      const quote = ch;
      i += 1;
      while (i < n) {
        if (css[i] === '\\' && i + 1 < n) {
          i += 2;
          continue;
        }
        if (css[i] === quote) {
          i += 1;
          break;
        }
        i += 1;
      }
      continue;
    }

    if (depth === 0) {
      if (ch === ';') {
        headerStart = i + 1;
      } else if (ch === '{') {
        const selectorText = css.slice(headerStart, i);
        activeTheme = classifyThemeSelector(selectorText);
        activeOpenBrace = i;
        depth = 1;
      }
    } else if (ch === '{') {
      depth += 1;
    } else if (ch === '}') {
      depth -= 1;
      if (depth === 0) {
        if (activeTheme) {
          blocks[activeTheme].push({ openBrace: activeOpenBrace, closeBrace: i });
        }
        activeTheme = null;
        activeOpenBrace = -1;
        headerStart = i + 1;
      }
    }
    i += 1;
  }

  return blocks;
}

function extractColorVarsFromBlock(body) {
  const stripped = body.replace(/\/\*[\s\S]*?\*\//g, '');
  const vars = {};
  const varRe = /--([A-Za-z0-9_-]+)\s*:\s*([^;]+);/g;
  let vm;
  while ((vm = varRe.exec(stripped)) !== null) {
    const parsed = parseColorToArgb(vm[2].trim());
    if (parsed) vars[vm[1]] = formatArgbHex(parsed);
  }
  return vars;
}

export function loadWowCssVariables(cssPath = WOW_CSS_ENTRY_PATH) {
  const expanded = expandCssImports(cssPath);
  const blocks = findThemeRuleBlocks(expanded);
  const dark = {};
  for (const b of blocks.dark) {
    Object.assign(dark, extractColorVarsFromBlock(expanded.slice(b.openBrace + 1, b.closeBrace)));
  }
  const light = { ...dark };
  for (const b of blocks.light) {
    Object.assign(light, extractColorVarsFromBlock(expanded.slice(b.openBrace + 1, b.closeBrace)));
  }
  return { dark, light };
}

function isDynamicBrush(key, skipPrefixes) {
  return skipPrefixes.some((prefix) => key.startsWith(prefix));
}

function checkForbiddenPunct(obj, currentPath, diffs) {
  if (typeof obj === 'string') {
    const scrubbed = obj.replace(/&(?:#x[0-9a-fA-F]+|#\d+|[a-zA-Z]+);/g, '');
    if (FORBIDDEN_PUNCT_RE.test(scrubbed)) {
      diffs.push({
        source: 'tokens-punctuation',
        theme: 'all',
        key: currentPath,
        message: `Forbidden punctuation in Tokens.json at ${currentPath}: ${JSON.stringify(obj)}`
      });
    }
    return;
  }
  if (Array.isArray(obj)) {
    obj.forEach((item, idx) => checkForbiddenPunct(item, `${currentPath}[${idx}]`, diffs));
    return;
  }
  if (obj && typeof obj === 'object') {
    for (const [k, v] of Object.entries(obj)) {
      if (k === 'char' || k === 'codepoint') continue;
      checkForbiddenPunct(v, currentPath ? `${currentPath}.${k}` : k, diffs);
    }
  }
}

export function auditDesignTokens({
  tokensPath = TOKENS_JSON_PATH,
  xamlPath = STYLES_XAML_PATH,
  wowCssEntryPath = WOW_CSS_ENTRY_PATH
} = {}) {
  const tokens = loadDesignTokens(tokensPath);
  const explicitXaml = loadExplicitXamlBrushes(xamlPath);
  const effectiveXaml = {
    dark: { ...BUILTIN_WINUI_BRUSHES.dark, ...explicitXaml.dark },
    light: { ...BUILTIN_WINUI_BRUSHES.light, ...explicitXaml.light }
  };
  const wow = loadWowCssVariables(wowCssEntryPath);
  const skipPrefixes = tokens.dynamicAccentBrushes?.skipPrefixes ?? [
    'VmAccent',
    'VmHeader',
    'VmChart',
    'VmGpuChart'
  ];

  const diffs = [];

  if (tokens.schemaVersion !== 1) {
    diffs.push({
      source: 'tokens-schema',
      theme: 'all',
      key: 'schemaVersion',
      message: `Expected schemaVersion 1, got ${tokens.schemaVersion}`
    });
  }

  for (const mode of ['dark', 'light']) {
    const sharedBrushes = tokens.brushes?.[mode] ?? {};
    const xamlOnly = tokens.xamlOnlyBrushes?.[mode] ?? {};
    const wowSurfaces = tokens.wowSurfaceTokens?.[mode] ?? {};

    // 1. Shared brushes: Tokens.json <-> WoW CSS and Tokens.json <-> Styles.xaml (explicit or WinUI built-in)
    for (const [key, rawTokenHex] of Object.entries(sharedBrushes)) {
      const tokenHex = formatArgbHex(parseColorToArgb(rawTokenHex));
      if (!tokenHex || tokenHex !== rawTokenHex.toUpperCase()) {
        diffs.push({
          source: 'tokens-format',
          theme: mode,
          key,
          message: `[${mode}] ${key}: expected canonical #AARRGGBB in Tokens.json, got ${rawTokenHex}`
        });
        continue;
      }

      const wowHex = wow[mode][key];
      if (!wowHex) {
        diffs.push({
          source: 'tokens-vs-wow',
          theme: mode,
          key,
          tokenHex,
          wowHex: null,
          message: `[${mode}] ${key}: missing in WoW CSS (Tokens.json=${tokenHex})`
        });
      } else if (wowHex !== tokenHex) {
        diffs.push({
          source: 'tokens-vs-wow',
          theme: mode,
          key,
          tokenHex,
          wowHex,
          message: `[${mode}] ${key}: Tokens.json=${tokenHex} vs WoW CSS=${wowHex}`
        });
      }

      const xamlHex = effectiveXaml[mode][key];
      if (!xamlHex) {
        diffs.push({
          source: 'tokens-vs-xaml',
          theme: mode,
          key,
          tokenHex,
          xamlHex: null,
          message: `[${mode}] ${key}: missing in Styles.xaml / WinUI built-ins (Tokens.json=${tokenHex})`
        });
      } else if (xamlHex !== tokenHex) {
        diffs.push({
          source: 'tokens-vs-xaml',
          theme: mode,
          key,
          tokenHex,
          xamlHex,
          message: `[${mode}] ${key}: Tokens.json=${tokenHex} vs Styles.xaml=${xamlHex}`
        });
      }
    }

    // 2. WoW surface tokens: Tokens.json <-> WoW CSS
    for (const [key, rawTokenHex] of Object.entries(wowSurfaces)) {
      const tokenHex = formatArgbHex(parseColorToArgb(rawTokenHex));
      const wowHex = wow[mode][key];
      if (wowHex !== tokenHex) {
        diffs.push({
          source: 'tokens-vs-wow',
          theme: mode,
          key,
          tokenHex,
          wowHex: wowHex ?? null,
          message: `[${mode}] ${key}: Tokens.json=${tokenHex} vs WoW CSS=${wowHex ?? 'MISSING'}`
        });
      }
    }

    // 3. XAML-only brushes: Tokens.json <-> explicit Styles.xaml
    for (const [key, rawTokenHex] of Object.entries(xamlOnly)) {
      const tokenHex = formatArgbHex(parseColorToArgb(rawTokenHex));
      const xamlHex = explicitXaml[mode][key];
      if (xamlHex !== tokenHex) {
        diffs.push({
          source: 'tokens-vs-xaml',
          theme: mode,
          key,
          tokenHex,
          xamlHex: xamlHex ?? null,
          message: `[${mode}] ${key}: Tokens.json xamlOnly=${tokenHex} vs Styles.xaml=${xamlHex ?? 'MISSING'}`
        });
      }
    }

    // 4. Unaccounted explicit non-dynamic brushes in Styles.xaml
    for (const [key, xamlHex] of Object.entries(explicitXaml[mode])) {
      if (isDynamicBrush(key, skipPrefixes)) continue;
      if (!(key in sharedBrushes) && !(key in xamlOnly)) {
        diffs.push({
          source: 'xaml-undeclared',
          theme: mode,
          key,
          xamlHex,
          message: `[${mode}] ${key}: explicit in Styles.xaml (${xamlHex}) but missing from Tokens.json`
        });
      }
    }

    // 5. Unaccounted non-dynamic color variables in WoW CSS
    for (const [key, wowHex] of Object.entries(wow[mode])) {
      if (isDynamicBrush(key, skipPrefixes)) continue;
      if (!(key in sharedBrushes) && !(key in wowSurfaces)) {
        diffs.push({
          source: 'wow-undeclared',
          theme: mode,
          key,
          wowHex,
          message: `[${mode}] ${key}: declared in WoW CSS (${wowHex}) but missing from Tokens.json`
        });
      }
    }
  }

  // 6. Verified glyph codepoint consistency
  for (const [name, entry] of Object.entries(tokens.glyphs ?? {})) {
    const cpMatch = typeof entry?.codepoint === 'string' && entry.codepoint.match(/^\\u([0-9A-Fa-f]{4})$/);
    if (!cpMatch) {
      diffs.push({
        source: 'tokens-glyph',
        theme: 'all',
        key: name,
        message: `Glyph ${name}: invalid codepoint format ${JSON.stringify(entry?.codepoint)}`
      });
      continue;
    }
    const expectedChar = String.fromCharCode(parseInt(cpMatch[1], 16));
    if (entry.char !== expectedChar) {
      diffs.push({
        source: 'tokens-glyph',
        theme: 'all',
        key: name,
        message: `Glyph ${name}: char does not match codepoint ${entry.codepoint}`
      });
    }
    if (!VALID_GLYPH_FONTS.has(entry.font)) {
      diffs.push({
        source: 'tokens-glyph',
        theme: 'all',
        key: name,
        message: `Glyph ${name}: unsupported font "${entry.font}"`
      });
    }
  }

  // 7. Forbidden UI punctuation in Tokens.json text metadata
  checkForbiddenPunct(tokens, '', diffs);

  return {
    diffs,
    summary: {
      sharedDark: Object.keys(tokens.brushes?.dark ?? {}).length,
      sharedLight: Object.keys(tokens.brushes?.light ?? {}).length,
      wowSurfaceDark: Object.keys(tokens.wowSurfaceTokens?.dark ?? {}).length,
      wowSurfaceLight: Object.keys(tokens.wowSurfaceTokens?.light ?? {}).length,
      xamlOnlyDark: Object.keys(tokens.xamlOnlyBrushes?.dark ?? {}).length,
      xamlOnlyLight: Object.keys(tokens.xamlOnlyBrushes?.light ?? {}).length,
      glyphs: Object.keys(tokens.glyphs ?? {}).length
    }
  };
}

function patchCssBlockVariables(blockBody, targetHexMap) {
  let out = '';
  let i = 0;
  const n = blockBody.length;
  let updates = 0;

  while (i < n) {
    if (blockBody[i] === '/' && blockBody[i + 1] === '*') {
      const end = blockBody.indexOf('*/', i + 2);
      const stop = end === -1 ? n : end + 2;
      out += blockBody.slice(i, stop);
      i = stop;
      continue;
    }

    if (blockBody[i] === '-' && blockBody[i + 1] === '-') {
      const slice = blockBody.slice(i);
      const match = slice.match(/^(--([A-Za-z0-9_-]+)\s*:\s*)([^;\r\n]+)(;)/);
      if (match) {
        const [full, prefix, varName, rawVal, semi] = match;
        const expectedHex = targetHexMap[varName];
        if (expectedHex) {
          const parsed = parseColorToArgb(rawVal.trim());
          const actualHex = parsed ? formatArgbHex(parsed) : null;
          if (actualHex !== expectedHex) {
            const trailingWs = rawVal.match(/\s*$/)?.[0] ?? '';
            out += `${prefix}${argbHexToCss(expectedHex)}${trailingWs}${semi}`;
            updates += 1;
            i += full.length;
            continue;
          }
        }
        out += full;
        i += full.length;
        continue;
      }
    }

    out += blockBody[i];
    i += 1;
  }

  return { text: out, updates };
}

export function syncDesignTokens({
  write = false,
  tokensPath = TOKENS_JSON_PATH,
  xamlPath = STYLES_XAML_PATH,
  wowCssEntryPath = WOW_CSS_ENTRY_PATH,
  wowTokensCssPath = WOW_TOKENS_CSS_PATH
} = {}) {
  let cssUpdates = 0;
  let updatedFile = false;

  if (write) {
    const tokens = loadDesignTokens(tokensPath);
    const css = readFileSync(wowTokensCssPath, 'utf8');
    const blocks = findThemeRuleBlocks(css);
    const edits = [];

    for (const mode of ['dark', 'light']) {
      const targetMap = {
        ...(tokens.brushes?.[mode] ?? {}),
        ...(tokens.wowSurfaceTokens?.[mode] ?? {})
      };
      for (const b of blocks[mode]) {
        const body = css.slice(b.openBrace + 1, b.closeBrace);
        const patched = patchCssBlockVariables(body, targetMap);
        if (patched.updates > 0) {
          edits.push({
            start: b.openBrace + 1,
            end: b.closeBrace,
            replacement: patched.text
          });
          cssUpdates += patched.updates;
        }
      }
    }

    if (edits.length > 0) {
      edits.sort((a, b) => b.start - a.start);
      let nextCss = css;
      for (const e of edits) {
        nextCss = nextCss.slice(0, e.start) + e.replacement + nextCss.slice(e.end);
      }
      if (nextCss !== css) {
        writeFileSync(wowTokensCssPath, nextCss, 'utf8');
        updatedFile = true;
      }
    }
  }

  const audit = auditDesignTokens({ tokensPath, xamlPath, wowCssEntryPath });
  return { ...audit, cssUpdates, updatedFile };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const checkOnly = process.argv.includes('--check');
  const write = !checkOnly;
  const result = syncDesignTokens({ write });
  const { summary, diffs, cssUpdates, updatedFile } = result;

  if (updatedFile) {
    console.log(`[sync-design-tokens] Updated ${cssUpdates} CSS variable(s) in 01-tokens-shell.css from Tokens.json.`);
  }

  if (diffs.length === 0) {
    console.log(
      `[sync-design-tokens] OK: 0 drift (shared=${summary.sharedDark}/${summary.sharedLight}, surfaces=${summary.wowSurfaceDark}/${summary.wowSurfaceLight}, xamlOnly=${summary.xamlOnlyDark}/${summary.xamlOnlyLight}, glyphs=${summary.glyphs}).`
    );
  } else {
    console.error(`[sync-design-tokens] FAIL: Found ${diffs.length} token difference(s):`);
    for (const d of diffs) {
      console.error(`  - [${d.source}] ${d.message}`);
    }
    process.exitCode = 1;
  }
}
