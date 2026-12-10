/**
 * Simplified Chinese (zh-CN, source/axis) + English (en) localization runtime for ExHyperV.WoW.
 * Traditional Chinese (zh-TW / zh-Hant) is intentionally dropped: all zh* locales map to zh-CN.
 * Safe to import in non-browser SSR / Node environments.
 */

import { EN_DICT } from './i18n-en.js';

export const LANGUAGE_STORAGE_KEY = 'exhyperv.language';

const hasOwn = Object.prototype.hasOwnProperty;
const listeners = new Set();

function isBrowser() {
  return typeof window !== 'undefined';
}

/**
 * Normalizes a saved or incoming language preference into `'system' | 'zh-CN' | 'en'`.
 * Accepts `'auto'` as `'system'`, and maps any `zh*` tag (including `zh-Hans`, `zh-TW`, `zh-HK`) to `'zh-CN'`.
 */
export function normalizeLangPreference(pref) {
  if (pref === null || pref === undefined) return 'system';
  const raw = String(pref).trim().replaceAll('_', '-').toLowerCase();
  if (!raw || raw === 'system' || raw === 'auto' || raw === 'default') return 'system';
  if (raw === 'zh' || raw.startsWith('zh-') || raw === 'cn' || raw === 'sc' || raw === 'chs' || raw === 'cht') {
    return 'zh-CN';
  }
  if (raw === 'en' || raw.startsWith('en-')) {
    return 'en';
  }
  return 'system';
}

function detectBrowserUiLang() {
  if (!isBrowser() || typeof navigator === 'undefined') return 'zh-CN';
  const rawList = Array.isArray(navigator.languages) && navigator.languages.length > 0
    ? navigator.languages
    : [navigator.language];
  for (const entry of rawList) {
    const tag = String(entry || '').trim().replaceAll('_', '-').toLowerCase();
    if (!tag || tag === 'und') continue;
    return tag === 'zh' || tag.startsWith('zh-') ? 'zh-CN' : 'en';
  }
  return 'zh-CN';
}

/**
 * Resolves `'system' | 'zh-CN' | 'en'` (or `'auto'`) to the active UI language `'zh-CN' | 'en'`.
 */
export function resolveUiLang(pref) {
  const normalized = normalizeLangPreference(pref);
  if (normalized === 'zh-CN') return 'zh-CN';
  if (normalized === 'en') return 'en';
  return detectBrowserUiLang();
}

function readStoredPreference() {
  if (!isBrowser()) return 'system';
  try {
    const params = new URLSearchParams(window.location.search);
    const queryLang = params.get('lang');
    if (queryLang) {
      const normalized = normalizeLangPreference(queryLang);
      if (normalized !== 'system' || queryLang.trim().toLowerCase() === 'auto' || queryLang.trim().toLowerCase() === 'system') {
        return normalized;
      }
    }
  } catch {}
  try {
    const saved = window.localStorage.getItem(LANGUAGE_STORAGE_KEY);
    if (saved !== null) return normalizeLangPreference(saved);
  } catch {}
  return 'system';
}

let currentPreference = readStoredPreference();
let currentUiLang = resolveUiLang(currentPreference);

export function syncDocumentLang(doc = typeof document !== 'undefined' ? document : null) {
  if (!doc || !doc.documentElement) return;
  doc.documentElement.lang = currentUiLang;
  doc.documentElement.setAttribute('data-ui-lang', currentUiLang);
}

export function getLangPreference() {
  return currentPreference;
}

export function getUiLang() {
  return currentUiLang;
}

export function isEnglish() {
  return currentUiLang === 'en';
}

export function getAcceptLanguage() {
  return currentUiLang === 'en' ? 'en-US,en;q=0.9' : 'zh-CN,zh;q=0.9';
}

export function getLocaleTag() {
  return currentUiLang === 'en' ? 'en-US' : 'zh-CN';
}

function notifyListeners(detail) {
  for (const fn of Array.from(listeners)) {
    try {
      fn(detail);
    } catch {}
  }
}

export function setLangPreference(pref, options = {}) {
  const { syncStorage = true, emit = true } = options;
  const nextPref = normalizeLangPreference(pref);
  const nextUiLang = resolveUiLang(nextPref);
  const changed = nextPref !== currentPreference || nextUiLang !== currentUiLang;

  currentPreference = nextPref;
  currentUiLang = nextUiLang;

  if (syncStorage && isBrowser()) {
    try {
      if (nextPref === 'system') {
        window.localStorage.removeItem(LANGUAGE_STORAGE_KEY);
      } else {
        window.localStorage.setItem(LANGUAGE_STORAGE_KEY, nextPref);
      }
    } catch {}
  }

  syncDocumentLang();

  const detail = {
    preference: nextPref === 'system' ? 'auto' : nextPref,
    wowPreference: nextPref,
    language: nextUiLang,
    uiLang: nextUiLang,
    source: 'wow-i18n'
  };

  if (changed) {
    notifyListeners(detail);
  }

  if (emit && changed && isBrowser()) {
    try {
      window.dispatchEvent(new CustomEvent('exhyperv:language-change', { detail }));
    } catch {}
  }

  return { preference: nextPref, uiLang: nextUiLang, changed };
}

export function onLanguageChange(callback) {
  if (typeof callback !== 'function') return () => {};
  listeners.add(callback);
  return () => {
    listeners.delete(callback);
  };
}

/**
 * Translates a canonical Simplified Chinese (`zh-CN`) string into the active UI language.
 * In `zh-CN` mode the input string is returned untouched.
 */
export function t(zh) {
  if (typeof zh !== 'string' || !zh) return zh;
  if (currentUiLang !== 'en') return zh;
  return hasOwn.call(EN_DICT, zh) ? EN_DICT[zh] : zh;
}

/**
 * Translates a canonical `zh-CN` template containing `{0}`, `{1}`, ... placeholders and formats it.
 */
export function tf(zh, ...args) {
  const template = t(zh);
  if (typeof template !== 'string') return template;
  return template.replace(/\{(\d+)\}/g, (match, indexStr) => {
    const idx = Number(indexStr);
    if (idx < 0 || idx >= args.length) return match;
    const val = args[idx];
    return val === null || val === undefined ? '' : String(val);
  });
}

/**
 * Marks a canonical `zh-CN` string stored in state or data tables for deferred translation via `t(...)` at render time.
 * Always returns the original `zh-CN` key verbatim so comparisons and bidirectional language toggling stay lossless.
 */
export function tk(zh) {
  return zh;
}

/**
 * Translates static elements annotated with `data-i18n`, `data-i18n-title`,
 * `data-i18n-placeholder`, and `data-i18n-aria`. Stores the original Chinese key
 * in the attribute when empty so toggling `zh-CN` <-> `en` works bidirectionally.
 */
/** @param {Document | Element | null} [root] */
export function applyStaticI18n(root = typeof document !== 'undefined' ? document : null) {
  syncDocumentLang();
  if (!root || typeof root.querySelectorAll !== 'function') return;

  const applyAttr = (attrName, datasetKey, readEl, writeEl) => {
    if ('hasAttribute' in root && typeof root.hasAttribute === 'function' && root.hasAttribute(attrName)) {
      const element = /** @type {HTMLElement} */ (root);
      let key = element.dataset[datasetKey];
      if (!key) {
        key = readEl(root);
        element.dataset[datasetKey] = key;
      }
      if (key) writeEl(root, t(key));
    }
    const nodes = root.querySelectorAll(`[${attrName}]`);
    for (const el of nodes) {
      let key = (/** @type {HTMLElement} */ (el)).dataset[datasetKey];
      if (!key) {
        key = readEl(el);
        (/** @type {HTMLElement} */ (el)).dataset[datasetKey] = key;
      }
      if (key) writeEl(el, t(key));
    }
  };

  applyAttr(
    'data-i18n',
    'i18n',
    (el) => el.textContent || '',
    (el, val) => { el.textContent = val; }
  );
  applyAttr(
    'data-i18n-title',
    'i18nTitle',
    (el) => el.getAttribute('title') || '',
    (el, val) => { el.setAttribute('title', val); }
  );
  applyAttr(
    'data-i18n-placeholder',
    'i18nPlaceholder',
    (el) => el.getAttribute('placeholder') || '',
    (el, val) => { el.setAttribute('placeholder', val); }
  );
  applyAttr(
    'data-i18n-aria',
    'i18nAria',
    (el) => el.getAttribute('aria-label') || '',
    (el, val) => { el.setAttribute('aria-label', val); }
  );
}

if (isBrowser()) {
  syncDocumentLang();

  window.addEventListener('exhyperv:language-change', (event) => {
    const detail = (/** @type {CustomEvent} */ (event))?.detail;
    if (!detail || typeof detail !== 'object' || detail.source === 'wow-i18n') return;
    const incoming = detail.preference ?? detail.wowPreference ?? detail.uiLang ?? detail.language;
    if (incoming !== undefined) {
      setLangPreference(incoming, { syncStorage: false, emit: false });
    }
  });

  window.addEventListener('storage', (event) => {
    if (event.key !== LANGUAGE_STORAGE_KEY) return;
    setLangPreference(event.newValue ?? 'system', { syncStorage: false, emit: false });
  });

  window.addEventListener('languagechange', () => {
    if (currentPreference === 'system') {
      setLangPreference('system', { syncStorage: false, emit: false });
    }
  });
}
