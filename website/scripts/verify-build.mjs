import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFile, access, readdir } from 'node:fs/promises';
import path from 'node:path';
import { selectImageSources, sourceHref } from '../src/data/image-source-selection.js';

const root = process.cwd();
await import('./verify-windows-catalog.mjs');
await import('./verify-ubuntu-catalog.mjs');
await import('./verify-os-descriptions.mjs');
const catalog = JSON.parse(await readFile(path.join(root, 'src/data/catalog.json'), 'utf8'));
const records = catalog.categories.flatMap(category => category.groups.flatMap(group =>
  group.devices.map(record => ({ ...record, family: category.name, branch: group.name }))));
const previews = JSON.parse(await readFile(path.join(root, 'src/data/system-previews.json'), 'utf8'));
const imageSources = JSON.parse(await readFile(path.join(root, 'src/data/image-sources.json'), 'utf8'));
const sourceReview = JSON.parse(await readFile(path.join(root, 'docs/image-source-review.json'), 'utf8'));
for (const finding of sourceReview.findings.filter(finding => finding.status === 'source_replaced')) {
  const architecture = finding.architecture.toLowerCase();
  const candidates = imageSources.records[finding.version_id][architecture];
  // The imported B review supersedes the older preliminary review for this panel.
  if (candidates.some(source => source.review_import)) continue;
  assert(!candidates.some(source => source.url === finding.url), `Retired mismatched source returned: ${finding.version_id}/${architecture}`);
  assert(candidates.some(source => source.url === finding.replacement_url), `Replacement source missing: ${finding.version_id}/${architecture}`);
}
const ids = records.map(r => r.codename);
assert.equal(new Set(ids).size, ids.length, 'Duplicate route IDs');
assert.equal(ids.length, catalog.total, 'Catalog total changed');
const aliases = [...catalog.architecture_aliases, ...catalog.version_aliases];
assert.equal(ids.length + aliases.length, catalog.route_total, 'Route total changed');
for (const record of records) {
  const file = path.join(root, 'dist/os', record.codename, 'index.html');
  const html = await readFile(file, 'utf8');
  assert(html.includes(`data-version="${record.codename}"`), `Missing route ${record.codename}`);
  assert(html.includes('aria-current="page"'), `No selected item on ${record.codename}`);
  assert(!/HarmonyOS|fonts\.googleapis|fonts\.gstatic|materialize-reference|vendor\.js/.test(html), 'Legacy or remote asset remains');
  assert(!/data-edition|class="edition-options"|data-architecture-(?:choice|static|preview|tags)="arm32"|href="\/[^"\s]*[?&](?:amp;)?edition=/i.test(html), `Unsupported architecture or edition UI on ${record.codename}`);
  const panels = record.architectures?.length ? record.architectures : ['default'];
  assert(html.includes('data-os-preview'), `Missing system preview: ${record.codename}`);
  assert.equal((html.match(/<img\b[^>]*\sclass="system-image"/g) || []).length, panels.length, `Missing architecture-specific images: ${record.codename}`);
  assert.equal((html.match(/data-image-sources/g) || []).length, panels.length, `Missing image sources rows: ${record.codename}`);
  assert(!html.includes('class="version-description"'), `Descriptions must stay empty: ${record.codename}`);
  for (const architecture of panels) {
    const preview = previews[record.codename][architecture];
    const candidates = imageSources.records[record.codename]?.[architecture];
    assert(candidates?.length >= 1, `Missing source candidates: ${record.codename}/${architecture}`);
    for (const source of candidates) {
      const url = new URL(source.url);
      assert(['http:', 'https:'].includes(url.protocol), `Invalid source URL: ${source.url}`);
      assert(source.verification?.status && source.verification?.checked_on, `Missing verification record: ${source.url}`);
      if (source.media_format === 'ESD') {
        const mediaUrl = new URL(source.direct_download_url || source.download_url || source.url);
        assert(mediaUrl.pathname.toLowerCase().endsWith('.esd'), `ESD source points to another file format: ${source.url}`);
        assert.equal(source.media_role, 'installation_components', `ESD must not be marked as ready ISO: ${source.url}`);
      }
    }
    const selectedSources = selectImageSources(candidates);
    assert.equal(new Set(selectedSources.map(source => source.provider)).size, selectedSources.length, `Duplicate source provider: ${record.codename}/${architecture}`);
    for (const source of selectedSources) {
      const sourceArchitecture = source.architecture || source.media_architecture;
      if (architecture !== 'default' && typeof sourceArchitecture === 'string' && ['x86', 'x64', 'arm64'].includes(sourceArchitecture.toLowerCase())) {
        assert.equal(sourceArchitecture.toLowerCase(), architecture, `Displayed source architecture mismatch: ${record.codename}/${architecture}`);
      }
      if (source.architecture && source.build_number) {
        const builds = Array.isArray(record.build_number) ? record.build_number : [record.build_number];
        assert(builds.map(String).includes(source.build_number.split('.')[0]), `Displayed source base build mismatch: ${record.codename}/${architecture}`);
      }
      const escaped = sourceHref(source).replaceAll('&', '&amp;').replaceAll('"', '&quot;');
      assert(html.includes(`href="${escaped}"`), `Source link not rendered: ${record.codename}/${architecture}: ${source.url}`);
    }
    assert.equal(preview.description, '', `Description must stay empty: ${record.codename}/${architecture}`);
    assert(html.includes(`data-architecture-preview="${architecture}"`), `Missing architecture preview: ${record.codename}/${architecture}`);
    if (preview.image) {
      assert(html.includes(`src="${preview.image}"`), `Wrong screenshot: ${record.codename}/${architecture}`);
      await access(path.join(root, 'dist', preview.image));
    } else {
      assert.equal(preview.image, null, `Missing image state: ${record.codename}/${architecture}`);
      const fullName = record.family === 'Ubuntu' && ['Server', 'Desktop', 'Cloud'].includes(record.branch) ? record.name.replace('Ubuntu', `Ubuntu ${record.branch}`) : record.name;
      const placeholder = html.match(new RegExp(`<figure\\b[^>]*data-placeholder-architecture="${architecture}"[^>]*>([\\s\\S]*?)<\\/figure>`));
      assert(placeholder?.[1].includes('src="/images/system-placeholder.svg"'), `Missing shared background: ${record.codename}/${architecture}`);
      assert(placeholder[1].includes(`>${fullName}</span>`), `Missing live placeholder text: ${record.codename}/${architecture}`);
    }
  }
  for (const architecture of record.architectures || []) {
    const attribute = record.architectures.length === 1 ? 'data-architecture-static' : 'data-architecture-choice';
    assert(html.includes(`${attribute}="${architecture}"`), `Missing ${architecture} option on ${record.codename}`);
  }
}
for (const alias of aliases) {
  const html = await readFile(path.join(root, 'dist/os', alias.codename, 'index.html'), 'utf8');
  assert(html.includes(`data-navigation-version="${alias.base_version_id}"`), `Alias does not select its canonical version: ${alias.codename}`);
  if (alias.architecture) assert(html.includes(`data-default-architecture="${alias.architecture}"`), `Wrong alias architecture: ${alias.codename}`);
  assert(!/data-edition|class="edition-options"|data-architecture-(?:choice|static|preview|tags)="arm32"|href="\/[^"\s]*[?&](?:amp;)?edition=/i.test(html), `Unsupported architecture or edition UI on alias ${alias.codename}`);
}
for (const slug of ['', ...ids, ...aliases.map(alias => alias.codename)]) {
  const current = await readFile(path.join(root, 'dist/os', slug, 'index.html'), 'utf8');
  assert(!/href="\/wiki(?:[\/"?#])/.test(current), `Old internal links remain: ${slug}`);
}
await assert.rejects(access(path.join(root, 'dist/wiki')), 'Removed /wiki/ routes must not be generated');
await assert.rejects(access(path.join(root, 'dist/os/windows-10-team-surface-hub/index.html')), 'Team page must be deleted');
const generatedRoutes = await readdir(path.join(root, 'dist/os'));
assert(!generatedRoutes.some(name => name.includes('arm32')), 'ARM32 routes must be removed');
await assert.rejects(access(path.join(root, 'dist/changelog')), 'Removed /changelog/ route must not be generated');
const home = await readFile(path.join(root, 'dist/index.html'), 'utf8');
assert(home.includes('id="home-title"') && home.includes('src="/images/home-model-poster.webp"'), 'Homepage must show the product and 3D model poster');
assert(home.includes('<home-model'), 'Homepage must include the interactive model');
await access(path.join(root, 'dist/images/home-model-poster.webp'));
await access(path.join(root, 'dist/models/exhyperv-icon.glb'));
const osHome = await readFile(path.join(root, 'dist/os/index.html'), 'utf8');
const osMain = osHome.match(/<main\b[^>]*>([\s\S]*?)<\/main>/);
assert(osMain && osMain[1].trim() === '', 'OS home must stay empty until a system is selected');
const sidebarFamilies = [...osHome.matchAll(/data-family="([^"]+)"/g)];
assert.deepEqual(sidebarFamilies.map(entry => entry[1]), catalog.categories.map(category => category.name), 'OS home sidebar must expose each available system family');
assert.equal((osHome.match(/data-lazy-family=/g) || []).length, catalog.categories.length, 'OS home collapsed families must lazy-hydrate');
const osApiIndex = JSON.parse(await readFile(path.join(root, 'dist/api/os/index.json'), 'utf8'));
assert.equal(osApiIndex.totalVersions, catalog.total, 'OS API index version count mismatch');
assert.equal(osApiIndex.categories.length, catalog.categories.length, 'OS API index category count mismatch');
await access(path.join(root, 'dist/api/os/navigation.json'));
for (const category of osApiIndex.categories) {
  await access(path.join(root, 'dist/api/os', `${category.id}.json`));
}
const docs = await readFile(path.join(root, 'dist/docs/index.html'), 'utf8');
assert(docs.includes('href="/docs/api/"'), 'Docs sidebar must include native Core API entry');
assert(docs.includes('href="/docs/gpu/"') && !docs.includes('href="/docs/gpu-driver-research/"'), 'Docs sidebar must link to GPU driver docs and omit hidden research archive entry');
assert(!docs.includes('href="/sdk/"'), 'Old SDK entry remains');
const docsApiOverview = await readFile(path.join(root, 'dist/docs/api/index.html'), 'utf8');
const docsApiVmBasic = await readFile(path.join(root, 'dist/docs/api/vm/basic/index.html'), 'utf8');
const docsApiConn = await readFile(path.join(root, 'dist/docs/api/business/connection/index.html'), 'utf8');
assert(docsApiOverview.includes('data-core-api-page="overview"') && docsApiOverview.includes('VmQueryService'), 'Core API overview must render inside Starlight');
assert(docsApiVmBasic.includes('data-core-api-page="vm/basic"') && docsApiConn.includes('data-core-api-page="business/connection"'), 'Core API capability pages must render inside Starlight');
const gpuDocs = await readFile(path.join(root, 'dist/docs/gpu/index.html'), 'utf8');
assert(gpuDocs.includes('data-docs-gpu-compat') && gpuDocs.includes('https://check.exhyperv.com'), 'GPU docs page must render GPU-PV support table and check.exhyperv.com command');
await access(path.join(root, 'dist/check.ps1'));
const gpuResearch = await readFile(path.join(root, 'dist/docs/gpu-driver-research/index.html'), 'utf8');
const gpuNvidia = await readFile(path.join(root, 'dist/docs/gpu-driver-research/nvidia/index.html'), 'utf8');
assert(gpuResearch.includes('data-docs-gpu-research') && gpuNvidia.includes('id="nvidia-geforce"'), 'GPU research pages must render overview and vendor anchors');
await assert.rejects(access(path.join(root, 'dist/sdk')), 'Removed /sdk/ route must not be generated');
await assert.rejects(access(path.join(root, 'dist/wow-bundles')), 'Removed wow-bundles directory must not be published');
const packagedFiles = await readdir(path.join(root, 'dist/packages'));
assert(!packagedFiles.some(name => name.endsWith('.wow')), 'Non-Survivalcraft .wow archives must not be bundled in static dist');
const notFoundHtml = await readFile(path.join(root, 'dist/404.html'), 'utf8');
assert(notFoundHtml.includes('data-i18n="notFoundTitle"') && notFoundHtml.includes('content="noindex"'), '404 page must render localized message with noindex');
await access(path.join(root, 'dist/robots.txt'));
const sitemapXml = await readFile(path.join(root, 'dist/sitemap.xml'), 'utf8');
assert(sitemapXml.includes('<loc>https://exhyperv.com/</loc>') && sitemapXml.includes('<loc>https://exhyperv.com/os/</loc>'), 'Sitemap must include canonical public routes');
assert(!sitemapXml.includes('<loc>https://exhyperv.com/desktop/</loc>'), 'Main site sitemap must not list demo.exhyperv.com /desktop/ route');
assert(home.includes('property="og:title"') && home.includes('rel="canonical" href="https://exhyperv.com/"'), 'Homepage must include OpenGraph and canonical metadata');
assert(home.includes('href="https://demo.exhyperv.com/desktop/"'), 'Homepage must link directly to demo.exhyperv.com/desktop/');
for (const name of [
  'Comfortaa-OFL.txt',
  'Resource-Han-Rounded-OFL.txt',
  'Astro-LICENSE.txt',
  'Three-LICENSE.txt',
  'WinOnWeb-LICENSE.txt',
  'FluentSystemIcons-LICENSE.txt',
  'DotNet-Runtime-LICENSE.txt',
  'THIRD_PARTY_NOTICES.txt',
]) {
  await access(path.join(root, 'dist/licenses', name));
}
const noticesText = await readFile(path.join(root, 'dist/licenses/THIRD_PARTY_NOTICES.txt'), 'utf8');
assert(noticesText.includes('WinOnWeb') && noticesText.includes('Survivalcraft'), 'Third-party notices must cover WinOnWeb and Survivalcraft');
const assets = await readdir(path.join(root, 'dist/_astro'));
assert(assets.some(name => name.endsWith('.woff2')), 'Missing bundled fonts');
const font = JSON.parse(await readFile(path.join(root, 'dist/licenses/resource-rounded-site-font.json'), 'utf8'));
const fontBytes = await readFile(path.join(root, 'dist/typefaces', font.file));
assert.equal(fontBytes.subarray(0, 4).toString(), 'wOF2', 'Chinese font is not a WOFF2 file');
assert.equal(fontBytes.length, font.bytes, 'Chinese font size mismatch');
assert.equal(createHash('sha256').update(fontBytes).digest('hex'), font.sha256, 'Chinese font checksum mismatch');
assert.deepEqual((await readdir(path.join(root, 'dist/typefaces'))).sort(), [font.file, 'resource-rounded.css'].sort(), 'Unexpected extra Chinese font assets');
const fontCss = await readFile(path.join(root, 'dist/typefaces/resource-rounded.css'), 'utf8');
assert.equal((fontCss.match(/@font-face/g) || []).length, 1, 'Chinese font must use one complete file');
assert(fontCss.includes(font.file) && !fontCss.includes('unicode-range'), 'Chinese font must not be subset by Unicode range');
await access(path.join(root, 'dist/images/system-placeholder.svg'));
await assert.rejects(access(path.join(root, 'dist/placeholders')), 'Per-version placeholder images must not be published');
assert(!(await readdir(path.join(root, 'dist'))).some(name => ['app.js','vendor.js','styles.css','fonts','theme.js'].includes(name)), 'Reference assets remain');
console.log(`Verified ${ids.length} version routes and ${aliases.length} compatibility aliases, empty modules, local fonts and license files.`);
