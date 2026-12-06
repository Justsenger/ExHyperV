import { getCollection } from 'astro:content';
import { categories } from '../data/catalog';
import { loadCoreApiDocs } from '../data/core-api-docs.mjs';

function visibleVersionPaths() {
  const paths = [];
  for (const category of categories) {
    for (const rawGroup of category.groups) {
      const group = /** @type {any} */ (rawGroup);
      const visibleIds = new Set([
        ...(group.primary_ids ?? group.devices.map((v) => v.codename)),
        ...(group.collections ?? []).flatMap((collection) => collection.version_ids ?? []),
      ]);
      for (const device of group.devices) {
        if (visibleIds.has(device.codename)) paths.push(`/os/${device.codename}/`);
      }
    }
  }
  return paths;
}

export async function GET({ site }) {
  const origin = (site ?? new URL('https://exhyperv.com')).toString().replace(/\/$/, '');
  const docsEntries = await getCollection('docs', ({ data }) => !data.draft);
  const docPaths = docsEntries
    .map((entry) => {
      const slug = entry.id === 'index' ? '' : entry.id.replace(/\/index$/, '');
      return slug ? `/${slug}/` : '/';
    })
    .filter((p) => !p.startsWith('/docs/gpu-driver-research/'))
    .sort();
  const apiPaths = loadCoreApiDocs().pages.map((page) => page.href);

  const paths = [
    ...new Set([
      '/',
      '/desktop/',
      ...docPaths,
      ...apiPaths,
      '/os/',
      ...visibleVersionPaths(),
    ]),
  ];

  const urls = paths
    .map((p) => `  <url><loc>${origin}${p}</loc></url>`)
    .join('\n');

  const xml = `<?xml version="1.0" encoding="UTF-8"?>\n<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n${urls}\n</urlset>\n`;
  return new Response(xml, {
    headers: { 'Content-Type': 'application/xml; charset=utf-8' },
  });
}
