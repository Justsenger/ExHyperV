import { getCollection } from 'astro:content';
import { versions } from '../data/catalog';
import { loadCoreApiDocs } from '../data/core-api-docs.mjs';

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
      ...versions.map((v) => `/os/${v.codename}/`),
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
