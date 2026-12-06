import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { existsSync } from 'node:fs';
import { test } from 'node:test';
import { selectImageSources } from '../src/data/image-source-selection.js';
import { isBlockedSource } from '../src/data/image-source-policy.js';
import { interfaceLanguage, normalizeLanguagePreference } from '../src/data/languages.js';
import { translate, translateGpuSignal } from '../src/data/interface-text.js';

const source = {
  url: 'https://zerofs.link/f/chinese/', origin_provider: 'massgrave', match: 'exact_version_arch', kind: 'mirror',
  variants: [
    { language: 'en-US', url: 'https://zerofs.link/f/english/' },
    { language: 'fr-FR', url: 'https://zerofs.link/f/french/' },
    { language: 'zh-CN', url: 'https://zerofs.link/f/chinese/' },
    { language: 'zh-TW', url: 'https://zerofs.link/f/traditional/' },
  ],
};

test('selects one actual file per publisher in the visitor language, with explicit fallbacks', () => {
  for (const [language, expected] of [['zh-CN', 'chinese'], ['zh-TW', 'traditional'], ['zh-HK', 'traditional'], ['en', 'english'], ['fr-FR', 'french'], ['ja', 'chinese']]) {
    const selected = selectImageSources([source], { language });
    assert.equal(selected.length, 1);
    assert.equal(selected[0].url, `https://zerofs.link/f/${expected}/`);
    assert.equal(selected[0].provider, 'massgrave');
  }
  const onlyEnglish = { ...source, variants: source.variants.filter(v => !v.language.startsWith('zh')) };
  assert.equal(selectImageSources([onlyEnglish])[0].language, 'en-US');
});

test('does not trade a confirmed architecture match for a preferred-language family collection', () => {
  const candidates = [
    { url: 'https://example.com/english.iso', language: 'en', match: 'exact_version_arch' },
    { url: 'https://example.com/chinese/', language: 'zh-CN', match: 'family_collection' },
  ];
  assert.equal(selectImageSources(candidates)[0].url, candidates[0].url);
});

test('preserves distinct variant_slot media specs on the same host and distinguishes Ubuntu Kylin / openKylin', () => {
  const fydeSpecs = [
    { url: 'https://download.fydeos.io/amd.img.zip', match: 'exact_version_arch', kind: 'official_media', variant_slot: 'amd-gpu', variant_label: 'AMD Graphics' },
    { url: 'https://download.fydeos.io/intel-modern.img.zip', match: 'exact_version_arch', kind: 'official_media', variant_slot: 'intel-modern', variant_label: 'Intel Modern' },
    { url: 'https://download.fydeos.io/intel-slim.img.zip', match: 'exact_version_arch', kind: 'official_media', variant_slot: 'intel-slim', variant_label: 'Intel Slim' },
  ];
  const selectedZh = selectImageSources(fydeSpecs, { language: 'zh-CN' });
  assert.equal(selectedZh.length, 3);
  assert.deepEqual(selectedZh.map(s => s.displayLabel), [
    'FydeOS 官方 (AMD Graphics)',
    'FydeOS 官方 (Intel Modern)',
    'FydeOS 官方 (Intel Slim)',
  ]);
  const selectedEn = selectImageSources(fydeSpecs, { language: 'en' });
  assert.deepEqual(selectedEn.map(s => s.displayLabel), [
    'FydeOS official (AMD Graphics)',
    'FydeOS official (Intel Modern)',
    'FydeOS official (Intel Slim)',
  ]);
  const kylinSources = [
    { url: 'https://cdimage.ubuntu.com/ubuntukylin/releases/24.04.5/release/ubuntukylin-24.04.5-desktop-amd64.iso', match: 'exact_version_arch', kind: 'official_media' },
    { url: 'https://releases.openkylin.top/2.0/openKylin-2.0-x86_64.iso', match: 'exact_version_arch', kind: 'official_media' },
  ];
  const kylinZh = selectImageSources(kylinSources, { language: 'zh-CN' });
  assert.deepEqual(kylinZh.map(s => s.displayLabel), ['优麒麟官方', '开放麒麟官方']);
  const kylinTw = selectImageSources(kylinSources, { language: 'zh-TW' });
  assert.deepEqual(kylinTw.map(s => s.displayLabel), ['優麒麟官方', '開放麒麟官方']);
});

test('blocks HelloWindows, Xunlei redirects, retired pc528 and their subdomains', () => {
  for (const url of ['https://hellowindows.cn/', 'https://www.hellowindows.cn/file', 'https://pan.xunlei.com/s/example', 'https://www.pc528.net/file']) {
    assert(isBlockedSource({ url }));
    assert.equal(selectImageSources([{ url }]).length, 0);
  }
  assert(isBlockedSource({ url: 'https://example.com/share', payload_probe: { final_url: 'https://pan.xunlei.com/s/example' } }));
});

test('stored Bob Pony and Massgrave alternatives point to individual media and keep their architecture', async () => {
  const data = JSON.parse(await readFile(new URL('../src/data/image-sources.json', import.meta.url), 'utf8'));
  let checked = 0;
  for (const arches of Object.values(data.records)) for (const [architecture, sources] of Object.entries(arches)) {
    assert(!sources.some(isBlockedSource));
    for (const candidate of sources.filter(s => ['bobpony', 'massgrave'].includes(s.origin_provider))) {
      const variants = candidate.variants?.length ? candidate.variants : [candidate];
      assert(variants.length > 0);
      assert.equal(new Set(variants.map(v => v.language)).size, variants.length);
      for (const variant of variants) {
        assert.equal(variant.declared_file.architecture, architecture);
        const url = new URL(variant.url);
        if (candidate.origin_provider === 'bobpony') {
          assert.equal(url.hostname, 'dl.bobpony.com');
          assert(/\.(iso|7z|zip|rar)$/i.test(url.pathname));
        } else {
          assert(url.hostname === 'zerofs.link' && /^\/f\/[^/]+\/?$/.test(url.pathname)
            || url.hostname === 'buzzheavier.com' && /^\/[^/]+\/?$/.test(url.pathname)
            || url.hostname.endsWith('.microsoft.com') && /\.iso$/i.test(url.pathname));
        }
        assert(!isBlockedSource(variant));
        checked++;
      }
    }
    for (const language of ['zh-CN', 'en', 'fr-FR']) {
      const selected = selectImageSources(sources, { language });
      assert.equal(new Set(selected.map(s => s.provider)).size, selected.length);
    }
  }
  assert(checked > 0);
  const win11 = data.records['windows-11-26h2'].x64;
  assert.equal(selectImageSources(win11).find(s => s.provider === 'massgrave').language, 'zh-CN');
  assert(selectImageSources(win11, { language: 'en' }).find(s => s.provider === 'massgrave').language.startsWith('en'));
});

test('site interface localization supports zh-CN, zh-TW and en consistently with clean punctuation', async () => {
  assert.equal(interfaceLanguage('zh-CN'), 'zh-CN');
  assert.equal(interfaceLanguage('zh-HK'), 'zh-TW');
  assert.equal(interfaceLanguage('zh-TW'), 'zh-TW');
  assert.equal(interfaceLanguage('ja-JP'), 'en');
  assert.equal(normalizeLanguagePreference('zh-TW'), 'zh-TW');
  assert.equal(normalizeLanguagePreference('fr-FR'), 'auto');

  const source = await readFile(new URL('../src/data/interface-text.js', import.meta.url), 'utf8');
  const keys = [
    'gpuDocs',
    'gpuResearchDocs',
    'gpuLeadUpdate',
    'gpuLeadThreshold',
    'gpuColSeries',
    'researchNavOverview',
    'researchNavAppendix',
    'researchRolePreThreshold',
    'researchRoleMinThreshold',
    'researchRoleComparison',
    'researchSpecWinThreshold',
    'researchSpecLinuxThreshold',
    'notFoundTitle',
    'notFoundLead',
    'backHome',
    'systemParameters',
  ];
  for (const key of keys) {
    for (const lang of ['zh-CN', 'zh-TW', 'en']) {
      const value = translate(key, lang);
      assert.notEqual(value, key, `Missing ${lang} translation for ${key}`);
      assert.equal(/[；;·]/.test(value), false, `Forbidden punctuation in ${lang}.${key}: ${value}`);
    }
  }
  assert.match(source, /'zh-CN':/);
  assert.match(source, /'zh-TW':/);
  assert.match(source, /\ben:/);

  const research = JSON.parse(await readFile(new URL('../src/data/gpu-pv-driver-research.json', import.meta.url), 'utf8'));
  for (const pkg of research.packages || []) {
    if (pkg.windows_gpupv_signal) {
      const enWin = translateGpuSignal(pkg.windows_gpupv_signal, 'win', 'en');
      const twWin = translateGpuSignal(pkg.windows_gpupv_signal, 'win', 'zh-TW');
      assert.notEqual(enWin, pkg.windows_gpupv_signal, `Untranslated English Windows GPU-PV signal: ${pkg.windows_gpupv_signal}`);
      assert.equal(/[；;·]/.test(enWin) || /[；;·]/.test(twWin), false);
    }
    if (pkg.linux_gpupv_signal) {
      const enLin = translateGpuSignal(pkg.linux_gpupv_signal, 'linux', 'en');
      const twLin = translateGpuSignal(pkg.linux_gpupv_signal, 'linux', 'zh-TW');
      assert.notEqual(enLin, pkg.linux_gpupv_signal, `Untranslated English Linux GPU-PV signal: ${pkg.linux_gpupv_signal}`);
      assert.equal(/[；;·]/.test(enLin) || /[；;·]/.test(twLin), false);
    }
  }

  const builtPages = [
    '../dist/index.html',
    '../dist/404.html',
    '../dist/desktop/index.html',
    '../dist/docs/index.html',
    '../dist/docs/gpu/index.html',
    '../dist/docs/gpu-driver-research/index.html',
    '../dist/docs/gpu-driver-research/nvidia/index.html',
    '../dist/docs/gpu-driver-research/packages/index.html',
    '../dist/docs/gpu-driver-research/appendix/index.html',
    '../dist/os/index.html',
    '../dist/os/windows-11-26h2/index.html',
  ];
  for (const rel of builtPages) {
    const fileUrl = new URL(rel, import.meta.url);
    if (!existsSync(fileUrl)) continue;
    const html = await readFile(fileUrl, 'utf8');
    assert(html.includes('data-site-language'), `Missing language switcher markup in ${rel}`);
    assert(/<div[^>]*data-site-language[^>]*\bhidden\b/.test(html), `Language switcher must remain hidden for V1 Chinese launch in ${rel}`);
    assert(
      /<\/header>\s*<script>[\s\S]*?previousElementSibling/.test(html),
      `Topbar in ${rel} must be followed by synchronous inline localization to prevent Chinese flash`,
    );
    for (const tagMatch of html.matchAll(/<[a-z0-9-]+\b[^>]*\bdata-i18n(?:-(?:aria|placeholder|title))?="[^"]+"[^>]*>/gi)) {
      const tag = tagMatch[0];
      const varsMatch = tag.match(/\bdata-i18n-vars="([^"]*)"/) || tag.match(/\bdata-i18n-vars='([^']*)'/);
      const vars = varsMatch
        ? JSON.parse(varsMatch[1].replaceAll('&quot;', '"').replaceAll('&#39;', "'").replaceAll('&amp;', '&'))
        : {};
      for (const attrMatch of tag.matchAll(/\bdata-i18n(?:-(?:aria|placeholder|title))?="([^"]+)"/g)) {
        const key = attrMatch[1];
        for (const lang of ['zh-CN', 'zh-TW', 'en']) {
          const translated = translate(key, lang, vars);
          assert.notEqual(translated, key, `Untranslated ${lang} key ${key} referenced in ${rel}`);
          assert.equal(/\{[a-zA-Z0-9_]+\}/.test(translated), false, `Unresolved placeholder in ${lang}.${key}: ${translated}`);
          assert.equal(/[；;·]/.test(translated), false, `Forbidden punctuation in ${lang}.${key}: ${translated}`);
        }
      }
    }
  }

  const apiUrl = new URL('../dist/api/index.html', import.meta.url);
  if (existsSync(apiUrl)) {
    const apiHtml = await readFile(apiUrl, 'utf8');
    const headerInitIdx = apiHtml.indexOf('id="api-header-init"');
    const apiDataIdx = apiHtml.indexOf('id="api-data"');
    assert(headerInitIdx > 0 && apiDataIdx > headerInitIdx, 'API header localization must execute before parsing the large api-data payload');
  }
});
