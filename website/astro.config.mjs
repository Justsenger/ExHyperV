import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import coreApi from './scripts/core-api-integration.mjs';
import { loadDevHttpsOptions } from './scripts/dev-https.mjs';
import { loadCoreApiDocs } from './src/data/core-api-docs.mjs';

const websiteRoot = path.dirname(fileURLToPath(import.meta.url));
const exhypervWowRoot = path.resolve(websiteRoot, '../src/ExHyperV.WoW');
const exhypervCoreContractsRoot = path.resolve(websiteRoot, '../src/ExHyperV.Core/Contracts');
const winOnWebRoot = path.resolve(websiteRoot, '../../WinOnWeb');
const fsAllow = [websiteRoot, exhypervWowRoot, exhypervCoreContractsRoot];
if (fs.existsSync(winOnWebRoot)) {
  fsAllow.push(winOnWebRoot);
}
const httpsOptions = loadDevHttpsOptions();
const coreApiDocs = loadCoreApiDocs();

export default defineConfig({
  site: 'https://exhyperv.com',
  output: 'static',
  trailingSlash: 'always',
  prefetch: false,
  integrations: [
    coreApi(),
    starlight({
      title: 'ExHyperV',
      description: '为 Windows 上的 Hyper-V 带来现代化桌面体验，集成虚拟机管理、GPU-PV 显卡分区、低延迟远程控制台与系统镜像图鉴。',
      locales: {
        root: {
          label: '简体中文',
          lang: 'zh-CN',
        },
      },
      pagination: false,
      disable404Route: true,
      favicon: '/favicon.ico',
      head: [
        { tag: 'meta', attrs: { name: 'theme-color', content: '#050912' } },
        { tag: 'meta', attrs: { property: 'og:image', content: 'https://exhyperv.com/images/home-model-poster.webp' } },
        { tag: 'link', attrs: { rel: 'icon', type: 'image/png', sizes: '32x32', href: '/favicon-32x32.png?v=2' } },
        { tag: 'link', attrs: { rel: 'apple-touch-icon', sizes: '180x180', href: '/apple-touch-icon.png?v=2' } },
        { tag: 'link', attrs: { rel: 'stylesheet', href: '/typefaces/resource-rounded.css' } },
      ],
      customCss: [
        './src/styles/brand.css',
        './src/styles/starlight-custom.css',
        './src/styles/gpu-docs.css',
        './src/styles/core-api-docs.css',
      ],
      routeMiddleware: './src/starlightRouteData.ts',
      components: {
        Header: './src/components/starlight/DocsHeader.astro',
        Sidebar: './src/components/starlight/DocsSidebar.astro',
        PageTitle: './src/components/starlight/DocsPageTitle.astro',
        ThemeProvider: './src/components/starlight/DocsThemeProvider.astro',
        ThemeSelect: './src/components/starlight/EmptyComponent.astro',
        Footer: './src/components/starlight/EmptyComponent.astro',
      },
      sidebar: [
        {
          label: 'GPU-PV 专栏',
          items: [
            { label: '系统版本', slug: 'docs/gpu-os-selection' },
            { label: '显卡与驱动支持', slug: 'docs/gpu' },
          ],
        },
        { label: '增强会话连接档位', slug: 'docs/enhanced-session' },
        coreApiDocs.sidebarGroup,
      ],
    }),
  ],
  devToolbar: { enabled: false },
  server: { host: '0.0.0.0', port: 5189 },
  vite: {
    build: { assetsInlineLimit: 0 },
    server: {
      strictPort: true,
      fs: { allow: fsAllow },
      ...(httpsOptions ? { https: httpsOptions } : {}),
      watch: { ignored: ['**/.cache/**'] },
    },
    ...(httpsOptions ? { preview: { https: httpsOptions } } : {}),
  },
});
