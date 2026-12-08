import assert from 'node:assert/strict';
import { existsSync, readFileSync } from 'node:fs';
import { test } from 'node:test';
import { buildOsApiIndex, buildOsCategoryPayload, buildOsNavigationPayload, listOsCategoryIds } from '../src/data/os-api.js';
import { isBlockedSource } from '../src/data/image-source-policy.js';
import { selectImageSources } from '../src/data/image-source-selection.js';

const catalog = JSON.parse(readFileSync(new URL('../src/data/catalog.json', import.meta.url), 'utf8'));

test('OS API index covers every category, canonical version, and alias cleanly', () => {
  const index = buildOsApiIndex();
  const categoryIds = listOsCategoryIds();

  assert.equal(index.schemaVersion, 1);
  assert.equal(index.categories.length, catalog.categories.length);
  assert.equal(new Set(categoryIds).size, catalog.categories.length);
  assert.equal(index.totalCategories, catalog.categories.length);
  assert.equal(index.totalVersions, catalog.total);
  assert.equal(index.versions.length, catalog.total);
  assert.equal(
    index.aliases.length,
    catalog.version_aliases.length + catalog.architecture_aliases.length,
  );

  for (const category of index.categories) {
    assert.equal(category.detailPath, `/api/os/${category.id}.json`);
    assert(category.versionCount > 0, `Empty category: ${category.id}`);
  }

  const win11 = index.versions.find(v => v.id === 'windows-11-26h2');
  assert(win11);
  assert.equal(win11.categoryId, 'windows');
  assert.equal(win11.hyperv.generation, 2);
  assert.equal(win11.hyperv.secureBootTemplate, 'MicrosoftWindows');

  const xp = index.versions.find(v => v.id === 'windows-xp-service-pack-3');
  assert(xp);
  assert.equal(xp.hyperv.generation, 1);
  assert.equal(xp.hyperv.secureBootTemplate, null);
});

test('OS API category payloads exclude blocked sources and include per-architecture Hyper-V hints', () => {
  for (const id of listOsCategoryIds()) {
    const payload = buildOsCategoryPayload(id);
    assert.equal(payload.schemaVersion, 1);
    assert.equal(payload.category.id, id);
    assert(payload.versions.length > 0, `Empty category payload: ${id}`);

    for (const version of payload.versions) {
      const panelNames = Object.keys(version.panels);
      assert(panelNames.length > 0, `Missing panels for ${version.id}`);
      for (const arch of panelNames) {
        const panel = version.panels[arch];
        assert(panel.hyperv.generation === 1 || panel.hyperv.generation === 2);
        assert(Array.isArray(panel.sources), `Missing selected sources array for ${version.id}/${arch}`);
        assert(!panel.sources.some(isBlockedSource), `Blocked source leaked into ${version.id}/${arch}`);
        for (const source of panel.sources) {
          assert.doesNotThrow(() => new URL(source.href));
          if (source.variants) {
            assert(!source.variants.some(isBlockedSource), `Blocked variant leaked into ${version.id}/${arch}`);
            for (const variant of source.variants) {
              assert.doesNotThrow(() => new URL(variant.href));
            }
          }
        }
      }
    }
  }

  const windowsPayload = buildOsCategoryPayload('windows');
  const win11 = windowsPayload.versions.find(v => v.id === 'windows-11-26h2');
  const massgrave = win11.panels.x64.sources.find(s => s.provider === 'massgrave');
  assert(massgrave.variants?.length > 1, 'Multi-language Massgrave variants must stay available');
  const enSelected = selectImageSources([
    {
      ...massgrave,
      url: massgrave.url || massgrave.href,
      direct_download_url: massgrave.directUrl,
      origin_provider: massgrave.originProvider,
      variants: massgrave.variants.map(v => ({
        url: v.url || v.href,
        direct_download_url: v.directUrl,
        origin_provider: v.originProvider || massgrave.originProvider,
        language: v.language,
        kind: v.kind || massgrave.kind,
        match: v.match || massgrave.match,
      })),
    },
  ], { language: 'en-US' });
  assert(enSelected[0].language.startsWith('en'), 'API variants must preserve English source selection');
});

test('OS API navigation tree covers all categories and matches total version count', () => {
  const nav = buildOsNavigationPayload();
  assert.equal(nav.schemaVersion, 1);
  assert.equal(nav.categories.length, catalog.categories.length);
  const deviceCount = nav.categories.reduce(
    (sum, category) => sum + category.groups.reduce((gSum, group) => gSum + group.devices.length, 0),
    0,
  );
  assert.equal(deviceCount, catalog.total);
});

test('built dist exports /api/os static JSON files and slimmed /os HTML pages', () => {
  const indexUrl = new URL('../dist/api/os/index.json', import.meta.url);
  if (!existsSync(indexUrl)) return;

  const distIndex = JSON.parse(readFileSync(indexUrl, 'utf8'));
  assert.equal(distIndex.totalVersions, catalog.total);
  for (const category of distIndex.categories) {
    const catUrl = new URL(`../dist/api/os/${category.id}.json`, import.meta.url);
    assert(existsSync(catUrl), `Missing built category JSON: ${category.id}`);
  }
  assert(existsSync(new URL('../dist/api/os/navigation.json', import.meta.url)));

  const opensuseHtml = readFileSync(new URL('../dist/os/opensuse-leap-15-5/index.html', import.meta.url), 'utf8');
  assert(!opensuseHtml.includes('data-image-source-options'), 'Inline source JSON must stay out of /os HTML');
  assert.equal(
    (opensuseHtml.match(/data-lazy-family=/g) || []).length,
    catalog.categories.length - 1,
    'Collapsed sidebar families must be deferred on detail pages',
  );
});
