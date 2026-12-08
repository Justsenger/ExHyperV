import { cp, mkdir, readdir, readFile, rm, stat, writeFile } from 'node:fs/promises';
import path from 'node:path';

const root = process.cwd();
const srcDir = path.join(root, 'dist');
const outDir = path.join(root, 'dist-pages');
const EXCLUDED_TOP_LEVEL = new Set(['desktop', 'apps', 'wow', 'win11', 'packages', '_headers']);

async function measureTree(dir) {
  let files = 0;
  let bytes = 0;
  for (const entry of await readdir(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      const sub = await measureTree(full);
      files += sub.files;
      bytes += sub.bytes;
    } else if (entry.isFile()) {
      files += 1;
      bytes += (await stat(full)).size;
    }
  }
  return { files, bytes };
}

async function collectTextFiles(dir, skipTopLevelAstro = false) {
  const results = [];
  for (const entry of await readdir(dir, { withFileTypes: true })) {
    if (skipTopLevelAstro && dir === outDir && entry.name === '_astro') continue;
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      results.push(...await collectTextFiles(full, false));
    } else if (entry.isFile() && /\.(html|js|mjs|css|json|xml|svg|txt|ps1|webmanifest)$/i.test(entry.name)) {
      results.push(full);
    }
  }
  return results;
}

// Pages excludes /desktop/, /apps/, /wow/, and /win11/, so drop any Vite chunks
// in _astro/ that are unreachable from the remaining published site.
async function pruneUnreachableAstroAssets() {
  const astroDir = path.join(outDir, '_astro');
  const queue = await collectTextFiles(outDir, true);
  const visited = new Set(queue);
  const reachable = new Set();
  const refRegex = /\/_astro\/([A-Za-z0-9._-]+\.(?:js|mjs|css|woff2?|ttf|otf|svg|png|webp|jpg|jpeg|gif|ico|wasm|json))|\.\/([A-Za-z0-9._-]+\.(?:js|mjs|css|woff2?|ttf|otf|svg|png|webp|jpg|jpeg|gif|ico|wasm|json))|url\((?:['"]?)\.?\/?([^)'"\s]+)(?:['"]?)\)/g;

  while (queue.length > 0) {
    const file = queue.pop();
    const content = await readFile(file, 'utf8');
    for (const match of content.matchAll(refRegex)) {
      const candidate = path.basename((match[1] || match[2] || match[3] || '').split('?')[0].split('#')[0]);
      if (!candidate) continue;
      const assetPath = path.join(astroDir, candidate);
      try {
        if ((await stat(assetPath)).isFile()) {
          reachable.add(candidate);
          if (!visited.has(assetPath) && /\.(js|mjs|css|json|svg)$/i.test(candidate)) {
            visited.add(assetPath);
            queue.push(assetPath);
          }
        }
      } catch {
        // Ignore non-_astro URLs matched by url(...)
      }
    }
  }

  let removed = 0;
  let removedBytes = 0;
  for (const entry of await readdir(astroDir, { withFileTypes: true })) {
    if (!entry.isFile() || reachable.has(entry.name)) continue;
    const full = path.join(astroDir, entry.name);
    removedBytes += (await stat(full)).size;
    await rm(full, { force: true });
    removed += 1;
  }
  return { removed, removedBytes };
}

await rm(outDir, { recursive: true, force: true });
await mkdir(outDir, { recursive: true });

for (const entry of await readdir(srcDir, { withFileTypes: true })) {
  if (EXCLUDED_TOP_LEVEL.has(entry.name)) continue;
  await cp(path.join(srcDir, entry.name), path.join(outDir, entry.name), { recursive: true });
}

await writeFile(path.join(outDir, 'CNAME'), 'exhyperv.com\n', 'utf8');
await writeFile(path.join(outDir, '.nojekyll'), '', 'utf8');

const pruned = await pruneUnreachableAstroAssets();
const summary = await measureTree(outDir);
console.log(
  `Prepared GitHub Pages artifact in dist-pages/: ${summary.files} files, ${(summary.bytes / 1024 / 1024).toFixed(2)} MB (pruned ${pruned.removed} unused _astro assets, ${(pruned.removedBytes / 1024 / 1024).toFixed(2)} MB).`,
);
