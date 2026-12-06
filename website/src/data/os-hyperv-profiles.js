// Unified gallery brand visuals, capture target profiles, and pure OS descriptions for all OS families.
import descriptions from './os-descriptions.json' with { type: 'json' };

const LEGACY_ICON_ALIASES = {
  windows: 'Windows',
  ubuntu: 'Ubuntu',
};

const BRAND_GLOWS = {
  Windows: 'rgba(56, 178, 255, 0.22)',
  Ubuntu: 'rgba(233, 84, 32, 0.24)',
  Debian: 'rgba(215, 10, 83, 0.24)',
  LinuxMint: 'rgba(135, 207, 62, 0.22)',
  Kali: 'rgba(54, 123, 240, 0.24)',
  Fedora: 'rgba(60, 110, 180, 0.26)',
  CentOS: 'rgba(156, 86, 184, 0.22)',
  RHEL: 'rgba(238, 0, 0, 0.22)',
  RockyLinux: 'rgba(16, 185, 129, 0.22)',
  AlmaLinux: 'rgba(56, 189, 248, 0.22)',
  ArchLinux: 'rgba(23, 147, 209, 0.24)',
  Manjaro: 'rgba(53, 191, 92, 0.22)',
  NixOS: 'rgba(82, 119, 195, 0.24)',
  openSUSE: 'rgba(115, 186, 37, 0.22)',
  Alpine: 'rgba(13, 89, 127, 0.30)',
  FreeBSD: 'rgba(171, 43, 40, 0.24)',
  Deepin: 'rgba(0, 150, 255, 0.24)',
  openEuler: 'rgba(30, 112, 235, 0.24)',
  Kylin: 'rgba(42, 130, 228, 0.24)',
  OpenWrt: 'rgba(0, 181, 226, 0.24)',
  iStoreOS: 'rgba(40, 132, 248, 0.24)',
  FnOS: 'rgba(45, 125, 255, 0.24)',
  TrueNAS: 'rgba(0, 149, 213, 0.24)',
  Unraid: 'rgba(241, 90, 44, 0.24)',
  Android: 'rgba(61, 220, 132, 0.22)',
  ChromeOS: 'rgba(66, 133, 244, 0.24)',
  FydeOS: 'rgba(230, 57, 92, 0.24)',
};

const BRAND_ACCENTS = {
  Windows: '#4cc2ff',
  Ubuntu: '#e95420',
  Debian: '#d70a53',
  LinuxMint: '#87cf3e',
  Kali: '#367bf0',
  Fedora: '#51a2da',
  CentOS: '#a14f8c',
  RHEL: '#ee0000',
  RockyLinux: '#10b981',
  AlmaLinux: '#38bdf8',
  ArchLinux: '#1793d1',
  Manjaro: '#35bf5c',
  NixOS: '#7ebae4',
  openSUSE: '#73ba25',
  Alpine: '#3897c8',
  FreeBSD: '#d63e38',
  Deepin: '#1c96ff',
  openEuler: '#3d8bff',
  Kylin: '#4396f7',
  OpenWrt: '#00b5e2',
  iStoreOS: '#3b8cff',
  FnOS: '#3d87ff',
  TrueNAS: '#0095d5',
  Unraid: '#f15a2c',
  Android: '#3ddc84',
  ChromeOS: '#4285f4',
  FydeOS: '#f04b6e',
};

function computeShortCode(version) {
  if (version?.release_version) {
    const clean = String(version.release_version).trim();
    if (clean.length <= 10) return clean.toUpperCase();
    return clean.split(/[-_ ]/)[0].slice(0, 10).toUpperCase();
  }
  const name = String(version?.name || '').trim();
  const winFeature = name.match(/\b(\d{2}H[12]|1\d{3}|20\d{2}(?:\s+R2)?)\b/i);
  if (winFeature) return winFeature[1].replace(/\s+/g, ' ').toUpperCase();
  const sp = name.match(/\bService Pack\s+([0-9a-z]+)$/i);
  if (sp) return `SP${sp[1].toUpperCase()}`;
  const num = name.match(/\b(\d+(?:\.\d+){0,2})\b/);
  if (num) return num[1];
  return name.split(/\s+/).slice(-1)[0]?.slice(0, 8).toUpperCase() || 'OS';
}

function computeKicker(version) {
  const family = String(version?.family || '').trim();
  const branch = String(version?.branch || '').trim();
  if (!branch) return family;
  if (branch.toLowerCase().startsWith(family.toLowerCase())) return branch;
  return `${family} / ${branch}`;
}

function isGen1Target(version, architecture) {
  if (architecture === 'x86') return true;
  const code = String(version?.codename || '').toLowerCase();
  const date = String(version?.release_date || '');
  if (version?.family === 'Windows') {
    if (/^(windows-(?:1-|2-|3-|95(?:-|$)|98(?:-|$)|me(?:-|$)|nt(?:-|$)|2000(?:-|$)|xp(?:-|$)|vista(?:-|$)|7(?:-|$)|thin-pc|posready|embedded)|server-(?:nt|2000|2003|2008)|hyper-v-server-2008|windows-pe-[123](?:-|$))/.test(code)) {
      return true;
    }
    if (date && date < '2012-08-01') return true;
  }
  if (version?.family === 'Ubuntu' && date && date < '2014-04-01') return true;
  if (/^(centos-6|android-x86)/.test(code)) return true;
  return false;
}

function extractVersionToken(version) {
  if (version?.release_version) return String(version.release_version).trim();
  const name = String(version?.name || '').trim();
  const m = name.match(/\b(\d+(?:\.\d+){0,3}(?:-[A-Za-z0-9.]+)?)\b/);
  return m ? m[1] : name;
}

function extractSeriesToken(version) {
  const token = extractVersionToken(version);
  const m = token.match(/^(\d+\.\d+)/);
  return m ? m[1] : token;
}

function fillTemplate(template, version) {
  const build = Array.isArray(version?.build_number)
    ? version.build_number.join('/')
    : String(version?.build_number || '');
  const fullName = version?.family === 'Ubuntu' && ['Server', 'Desktop', 'Cloud'].includes(version?.branch)
    ? String(version.name || '').replace('Ubuntu', `Ubuntu ${version.branch}`)
    : String(version?.name || '');
  return template
    .replaceAll('{name}', fullName)
    .replaceAll('{version}', extractVersionToken(version))
    .replaceAll('{series}', extractSeriesToken(version))
    .replaceAll('{build}', build);
}

function resolveUbuntuSummary(version) {
  const name = String(version?.name || '').trim();
  const branch = String(version?.branch || '');
  const m = name.match(/\b(\d+\.\d+)(?:\.(\d+))?(?:\.(\d+))?/);
  if (!m) return '';
  const majorMinor = m[1];
  const point = m[2];
  const respin = m[3];
  const meta = descriptions.ubuntu_releases?.[majorMinor];
  if (!meta) return '';

  const ltsSuffix = meta.lts ? ' LTS' : '';
  const codeTag = meta.codename && meta.codename !== majorMinor ? `（${meta.codename}）` : '';

  if (branch === 'Cloud') {
    return `Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 官方预置云镜像，集成 cloud-init 自动化初始化能力，适合快速批量构建标准化 Linux 服务器实例。`;
  }

  if (branch === 'Flavors') {
    const fullVer = [majorMinor, point, respin].filter(Boolean).join('.');
    if (/^Kubuntu\b/i.test(name)) {
      return `基于 Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 构建的官方 KDE Plasma 桌面衍生版（${fullVer}），兼具现代可定制桌面交互与长期稳定软件仓库。`;
    }
    if (/^Xubuntu\b/i.test(name)) {
      return `基于 Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 构建的官方 Xfce 轻量桌面衍生版（${fullVer}），资源占用低、响应轻快，兼顾简洁界面与稳定生态。`;
    }
    if (/^Ubuntu MATE\b/i.test(name)) {
      return `基于 Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 构建的官方 MATE 经典桌面衍生版（${fullVer}），延续传统高效桌面布局与成熟软件支持。`;
    }
  }

  if (branch === 'Server') {
    if (respin) {
      return `Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 第 ${point} 次维护点版的修订重制服务器镜像，修正打包缺陷并汇总阶段性安全补丁，面向稳定服务部署。`;
    }
    if (point) {
      return `Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 的第 ${point} 次维护点版服务器镜像，整合阶段性安全更新与内核修补，默认精简桌面以服务生产与测试环境。`;
    }
    return `Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 服务器版，默认精简图形界面，${meta.highlight}，适合服务端与基础设施部署。`;
  }

  // Desktop
  if (respin) {
    return `Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 第 ${point} 次维护点版的介质修订重制桌面镜像，修复原镜像打包缺陷并延续完整长期支持底座。`;
  }
  if (point) {
    return `Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 的第 ${point} 次维护点版桌面镜像，整合阶段性安全更新与硬件启用栈迭代，兼顾稳定周期与现代桌面生态。`;
  }
  return `Ubuntu ${majorMinor}${ltsSuffix}${codeTag} 桌面版，${meta.highlight}。`;
}

export function resolveOsSummary(version) {
  const code = String(version?.codename || '');
  if (!code) return '';

  // L1: Exact hand-crafted version description
  if (descriptions.versions?.[code]) {
    return descriptions.versions[code];
  }

  // L2a: Windows Server Semi-Annual Channel
  const sacMatch = code.match(/^windows-server-version-([0-9a-z]+)$/);
  if (sacMatch && descriptions.windows_server_sac?.[sacMatch[1]]) {
    return descriptions.windows_server_sac[sacMatch[1]];
  }

  // L2b: Windows 10 IoT Core feature versions
  const iotCoreMatch = code.match(/^windows-10-iot-core-(\d{4})$/);
  if (iotCoreMatch) {
    const build = Array.isArray(version?.build_number) ? version.build_number[0] : (version?.build_number || '');
    const buildText = build ? `（Build ${build}）` : '';
    return `基于 Windows 10 ${iotCoreMatch[1]} 核心构建的 Windows 10 IoT Core 嵌入式系统${buildText}，面向无传统完整桌面的专用硬件与 UWP 物联网设备场景。`;
  }

  // L2c: Windows Service Packs (Desktop & Server)
  const spMatch = code.match(/^(.+)-service-pack-([0-9a-z]+)$/);
  if (spMatch && descriptions.windows_sp_bases?.[spMatch[1]]) {
    const baseLabel = descriptions.windows_sp_bases[spMatch[1]];
    const spNum = spMatch[2].toUpperCase();
    const joiner = baseLabel.endsWith('）') ? '的' : ' 的';
    return `${baseLabel}${joiner} Service Pack ${spNum} 服务包版本，汇总阶段性安全补丁、缺陷修复与硬件兼容改进，用于历史环境与软件兼容对照。`;
  }

  // L2d: Windows PE platform mapping
  if (descriptions.winpe_platforms?.[code]) {
    return `基于 ${descriptions.winpe_platforms[code]} 构建的轻量级 Windows 预安装环境，常用于系统安装部署、磁盘分区、离线修复与自动化维护场景。`;
  }

  // L2e: Ubuntu structured release & point-release resolver
  if (version?.family === 'Ubuntu') {
    const ub = resolveUbuntuSummary(version);
    if (ub) return ub;
  }

  // L3a: Branch-level future-proof template (guarantees zero empty pages for future additions)
  const branchKey = `${version?.family || ''}::${version?.branch || ''}`;
  if (descriptions.branch_templates?.[branchKey]) {
    return fillTemplate(descriptions.branch_templates[branchKey], version);
  }

  // L3b: Family-level ultimate safety net
  if (descriptions.family_templates?.[version?.family || '']) {
    return fillTemplate(descriptions.family_templates[version.family], version);
  }

  return `${version?.name || code} 操作系统发行版本，收录对应架构的官方或归档安装介质以供系统体验与环境验证。`;
}

export function getHyperVProfile(version, architecture) {
  const rawIcon = version?.familyIcon || version?.icon || 'Windows';
  const assetName = LEGACY_ICON_ALIASES[rawIcon] || rawIcon;
  const gen1 = isGen1Target(version, architecture);
  const captureWidth = gen1 ? 1024 : 1280;
  const captureHeight = gen1 ? 768 : 800;

  return {
    iconKey: assetName,
    brandIcon: `/ui-design/os/${encodeURIComponent(assetName)}.svg`,
    brandGlow: BRAND_GLOWS[assetName] || 'rgba(56, 178, 255, 0.20)',
    brandAccent: BRAND_ACCENTS[assetName] || '#58ccff',
    vmGeneration: gen1 ? 1 : 2,
    captureWidth,
    captureHeight,
    kicker: computeKicker(version),
    shortCode: computeShortCode(version),
    releaseDate: version?.release_date || '',
    summary: resolveOsSummary(version),
  };
}
