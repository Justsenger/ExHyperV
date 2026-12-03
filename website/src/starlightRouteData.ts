import { defineRouteMiddleware } from '@astrojs/starlight/route-data';
import {
  researchSectionsMap,
  pickDriverLines,
  pickNarrativeSections,
} from './data/gpu-research-pages.js';
import { loadCoreApiDocs } from './data/core-api-docs.mjs';

function pruneStaleApiSidebarEntries(entries: any[], validApiHrefs: Set<string>): any[] {
  const result: any[] = [];
  for (const entry of entries || []) {
    if (entry.type === 'link') {
      if (entry.href === '/docs/gpu/') {
        result.push({ ...entry, label: 'GPU-PV 支持' });
        continue;
      }
      if (typeof entry.href === 'string' && entry.href.startsWith('/docs/api/') && !validApiHrefs.has(entry.href)) {
        continue;
      }
      result.push(entry);
    } else if (entry.type === 'group') {
      const nextEntries = pruneStaleApiSidebarEntries(entry.entries, validApiHrefs);
      if (nextEntries.length > 0) {
        result.push({ ...entry, entries: nextEntries });
      }
    } else {
      result.push(entry);
    }
  }
  return result;
}

function buildResearchHeadings(id: string) {
  if (id === 'docs/gpu-driver-research') {
    const overviewSections = pickNarrativeSections(['cross-vendor', 'limitations', 'reproduce']);
    return [
      { depth: 2, slug: 'research-scope', text: '说明与判定方式' },
      ...overviewSections.map((section: any) => ({
        depth: 2,
        slug: section.id,
        text: section.title,
      })),
    ];
  }

  const prefix = 'docs/gpu-driver-research/';
  if (!id.startsWith(prefix)) return null;
  const slug = id.slice(prefix.length);
  const meta = (researchSectionsMap as Record<string, any>)[slug];
  if (!meta) return null;

  const headings: Array<{ depth: number; slug: string; text: string }> = [];
  if (slug === 'packages') {
    headings.push({ depth: 2, slug: 'corpus-index', text: '安装包检索表' });
  }
  if (meta.vendor) {
    for (const line of pickDriverLines(meta.vendor)) {
      headings.push({
        depth: 2,
        slug: line.id,
        text: line.title || line.series || line.id,
      });
    }
  }
  for (const section of pickNarrativeSections(meta.sectionIds)) {
    headings.push({
      depth: 2,
      slug: section.id,
      text: section.title,
    });
  }
  return headings;
}

export const onRequest = defineRouteMiddleware((context) => {
  const { starlightRoute } = context.locals;
  const validApiHrefs = new Set(
    loadCoreApiDocs().pages
      .filter((page: any) => page.groupKind !== 'shared')
      .map((page: any) => page.href),
  );
  starlightRoute.sidebar = pruneStaleApiSidebarEntries(starlightRoute.sidebar, validApiHrefs);

  const extraHeadings = buildResearchHeadings(starlightRoute.id);
  if (!extraHeadings || extraHeadings.length === 0 || !starlightRoute.toc) return;

  starlightRoute.toc.items = [
    {
      depth: 2,
      slug: '_top',
      text: '概述',
      children: [],
    },
    ...extraHeadings.map((h) => ({
      ...h,
      children: [],
    })),
  ];
});
