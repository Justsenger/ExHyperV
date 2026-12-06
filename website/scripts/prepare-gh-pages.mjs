import { cp, mkdir, readdir, rm, stat, writeFile } from 'node:fs/promises';
import path from 'node:path';

const root = process.cwd();
const srcDir = path.join(root, 'dist');
const outDir = path.join(root, 'dist-pages');
const EXCLUDED_TOP_LEVEL = new Set(['desktop', 'apps', 'wow', 'win11', 'packages', '_headers']);

const DEMO_REDIRECTS = [
  ['desktop', 'https://demo.exhyperv.com/desktop/'],
  ['apps/exhyperv', 'https://demo.exhyperv.com/apps/exhyperv/'],
  ['apps/exhyperv-console', 'https://demo.exhyperv.com/apps/exhyperv-console/'],
];

function renderRedirectHtml(targetUrl) {
  const escaped = targetUrl.replaceAll('&', '&amp;').replaceAll('"', '&quot;');
  return `<!doctype html>
<html lang="zh-CN">
<head>
  <meta charset="utf-8">
  <meta name="robots" content="noindex">
  <meta http-equiv="refresh" content="0;url=${escaped}">
  <link rel="canonical" href="${escaped}">
  <title>Redirecting to ExHyperV Online Demo</title>
  <script>location.replace(${JSON.stringify(targetUrl)} + location.search + location.hash);</script>
</head>
<body>
  <p>正在跳转到在线体验：<a href="${escaped}">${escaped}</a></p>
</body>
</html>
`;
}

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

await rm(outDir, { recursive: true, force: true });
await mkdir(outDir, { recursive: true });

for (const entry of await readdir(srcDir, { withFileTypes: true })) {
  if (EXCLUDED_TOP_LEVEL.has(entry.name)) continue;
  await cp(path.join(srcDir, entry.name), path.join(outDir, entry.name), { recursive: true });
}

for (const [relDir, targetUrl] of DEMO_REDIRECTS) {
  const targetDir = path.join(outDir, relDir);
  await mkdir(targetDir, { recursive: true });
  await writeFile(path.join(targetDir, 'index.html'), renderRedirectHtml(targetUrl), 'utf8');
}

await writeFile(path.join(outDir, 'CNAME'), 'exhyperv.com\n', 'utf8');
await writeFile(path.join(outDir, '.nojekyll'), '', 'utf8');

const summary = await measureTree(outDir);
console.log(
  `Prepared GitHub Pages artifact in dist-pages/: ${summary.files} files, ${(summary.bytes / 1024 / 1024).toFixed(2)} MB.`,
);
