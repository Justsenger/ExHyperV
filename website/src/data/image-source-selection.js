import { inferSourceLanguage, languageRank, interfaceLanguage } from './languages.js';
import { isBlockedSource } from './image-source-policy.js';

// Keep language alternatives in the data; show one precise link per publisher (or publisher + media slot).
function baseSourceProvider(source) {
  if (source.origin_provider === 'massgrave') return { id: 'massgrave', label: 'Massgrave' };
  if (source.origin_provider === 'bobpony') return { id: 'bobpony', label: 'Bob Pony' };
  const parsed = new URL(source.url);
  const host = parsed.hostname.toLowerCase().replace(/^www\./, '');
  const lowerPath = parsed.pathname.toLowerCase();
  const matchDomain = domain => host === domain || host.endsWith(`.${domain}`);

  if (matchDomain('microsoft.com') || matchDomain('windowsupdate.com') || host === 'my.visualstudio.com') return { id: 'microsoft', label: 'Microsoft' };
  if (matchDomain('archive.org')) return { id: 'archive', label: 'Internet Archive' };
  if (matchDomain('ubuntukylin.com') || (matchDomain('ubuntu.com') && lowerPath.startsWith('/ubuntukylin/'))) return { id: 'ubuntukylin', label: '优麒麟官方' };
  if (matchDomain('openkylin.top')) return { id: 'openkylin', label: '开放麒麟官方' };
  if (matchDomain('ubuntu.com')) return { id: 'ubuntu', label: 'Ubuntu 官方' };
  if (host === 'github.com' && parsed.pathname.startsWith('/ms-iot/')) return { id: 'microsoft', label: 'Microsoft' };
  if (matchDomain('debian.org')) return { id: 'debian', label: 'Debian 官方' };
  if (matchDomain('linuxmint.com')) return { id: 'linuxmint', label: 'Linux Mint 官方' };
  if (matchDomain('kali.org')) return { id: 'kali', label: 'Kali 官方' };
  if (matchDomain('fedoraproject.org')) return { id: 'fedora', label: 'Fedora 官方' };
  if (matchDomain('centos.org')) return { id: 'centos', label: 'CentOS 官方' };
  if (matchDomain('redhat.com')) return { id: 'redhat', label: 'Red Hat 官方' };
  if (matchDomain('rockylinux.org')) return { id: 'rocky', label: 'Rocky Linux 官方' };
  if (matchDomain('almalinux.org')) return { id: 'alma', label: 'AlmaLinux 官方' };
  if (matchDomain('archlinux.org') || host === 'geo.mirror.pkgbuild.com') return { id: 'arch', label: 'Arch Linux 官方' };
  if (matchDomain('manjaro.org')) return { id: 'manjaro', label: 'Manjaro 官方' };
  if (matchDomain('nixos.org')) return { id: 'nixos', label: 'NixOS 官方' };
  if (matchDomain('opensuse.org')) return { id: 'opensuse', label: 'openSUSE 官方' };
  if (matchDomain('alpinelinux.org')) return { id: 'alpine', label: 'Alpine 官方' };
  if (matchDomain('freebsd.org')) return { id: 'freebsd', label: 'FreeBSD 官方' };
  if (matchDomain('deepin.org') || matchDomain('deepin.com')) return { id: 'deepin', label: 'deepin 官方' };
  if (matchDomain('openeuler.org')) return { id: 'openeuler', label: 'openEuler 官方' };
  if (matchDomain('kylinos.cn')) return { id: 'kylinos', label: '银河麒麟官方' };
  if (matchDomain('openwrt.org')) return { id: 'openwrt', label: 'OpenWrt 官方' };
  if (matchDomain('koolcenter.com') || matchDomain('istoreos.com')) return { id: 'istoreos', label: 'iStoreOS 官方' };
  if (matchDomain('fnnas.com')) return { id: 'fnos', label: '飞牛官方' };
  if (matchDomain('truenas.com') || matchDomain('truenas.net') || matchDomain('freenas.org') || matchDomain('ixsystems.com')) return { id: 'truenas', label: 'TrueNAS 官方' };
  if (matchDomain('unraid.net')) return { id: 'unraid', label: 'Unraid 官方' };
  if (matchDomain('blissos.org') || matchDomain('blissroms.org') || matchDomain('blissroms.com')) return { id: 'blissos', label: 'Bliss OS 官方' };
  if (matchDomain('lineageos.org')) return { id: 'lineageos', label: 'LineageOS 官方' };
  if (matchDomain('android-x86.org')) return { id: 'android-x86', label: 'Android-x86 官方' };
  if (matchDomain('google.com') || matchDomain('chromeenterprise.google') || host === 'chromeos.google') return { id: 'google', label: 'Google 官方' };
  if (matchDomain('fydeos.io') || matchDomain('fydeos.com')) return { id: 'fydeos', label: 'FydeOS 官方' };
  if (matchDomain('openfyde.io')) return { id: 'openfyde', label: 'openFyde 官方' };
  if (matchDomain('sourceforge.net')) return { id: 'sourceforge', label: 'SourceForge' };
  if (matchDomain('github.com') || host === 'objects.githubusercontent.com') return { id: 'github', label: 'GitHub' };
  if (matchDomain('fosshub.com')) return { id: 'fosshub', label: 'FossHub' };
  if (matchDomain('kernel.org')) return { id: 'kernel-org', label: 'kernel.org' };

  const providers = {
    'uupdump.net': ['uup', 'UUP dump'],
    'mirrors.aliyun.com': ['aliyun', '阿里云'],
    'mirrors.tuna.tsinghua.edu.cn': ['tuna', '清华大学'],
    'mirrors.bfsu.edu.cn': ['bfsu', '北京外国语大学'],
    'mirrors.ustc.edu.cn': ['ustc', '中科大'],
    'mirrors.nju.edu.cn': ['nju', '南京大学'],
    'mirror.nju.edu.cn': ['nju', '南京大学'],
    'mirror.sjtu.edu.cn': ['sjtu', '上海交大'],
    'mirrors.sjtug.sjtu.edu.cn': ['sjtu', '上海交大'],
    'mirrors.zju.edu.cn': ['zju', '浙江大学'],
    'mirrors.hust.edu.cn': ['hust', '华中科大'],
    'mirror.iscas.ac.cn': ['iscas', '中科院软件所'],
    'mirrors.huaweicloud.com': ['huawei', '华为云'],
    'repo.huaweicloud.com': ['huawei', '华为云'],
    'mirrors.cloud.tencent.com': ['tencent', '腾讯云'],
    'mirrors.163.com': ['netease', '网易镜像'],
    'mirrors.cernet.edu.cn': ['cernet', 'CERNET'],
    'mirror.lzu.edu.cn': ['lzu', '兰州大学'],
    'mirrors.pku.edu.cn': ['pku', '北京大学'],
    'mirror.math.princeton.edu': ['princeton', '普林斯顿大学'],
    'ftp.jaist.ac.jp': ['jaist', 'JAIST'],
    'ftp5.gwdg.de': ['gwdg', 'GWDG'],
    'ftp.gwdg.de': ['gwdg', 'GWDG'],
    'ftp.acc.umu.se': ['umu', '于默奥大学'],
    'free.nchc.org.tw': ['nchc', 'NCHC 国网中心'],
    'opensource.nchc.org.tw': ['nchc', 'NCHC 国网中心'],
    'winworldpc.com': ['winworld', 'WinWorld'],
    'sdfox7.com': ['sdfox7', 'SDfox7'],
    'legacyupdate.net': ['legacy-update', 'Legacy Update'],
    'files.rg-adguard.net': ['rg-adguard', 'RG-Adguard'],
    'msembedded.biz': ['msembedded', 'MS Embedded'],
    'betaarchive.com': ['betaarchive', 'BetaArchive'],
    'mirror.ps.kz': ['ps-internet', 'PS Internet'],
    'dl.bobpony.com': ['bobpony', 'Bob Pony'],
    'massgrave.dev': ['massgrave', 'Massgrave'],
    'imsdn.cn': ['imsdn', 'IMSDN'],
    'mirror.winx.run': ['winx', 'WinX-M'],
  };
  const [id, label] = providers[host] || [host, host];
  return { id, label };
}

export function sourceProvider(source) {
  const base = baseSourceProvider(source);
  const slot = typeof source.variant_slot === 'string' ? source.variant_slot.trim() : '';
  if (!slot) return { ...base, baseId: base.id, variantLabel: null };
  return {
    id: `${base.id}:${slot}`,
    baseId: base.id,
    label: base.label,
    variantLabel: source.variant_label || null,
  };
}

export function sourceHref(source) {
  // Keep the original file URL in the data, but open a specific reviewable page when supplied.
  const candidate = source.source_page_url || source.url;
  try { return /^https?:$/.test(new URL(candidate).protocol) ? candidate : source.url; }
  catch { return source.url; }
}

export function isEligibleSource(source) {
  return source.display_eligible !== false && !isBlockedSource(source);
}

export function sourceFormatTag(source) {
  const raw = String(source.media_format || '').toUpperCase();
  const labels = {
    IMG_GZ: 'IMG.GZ',
    IMG_XZ: 'IMG.XZ',
    IMG_ZIP: 'IMG.ZIP',
    IMG: 'IMG',
    VHD: 'VHD',
    VHDX: 'VHDX',
    VHD_XZ: 'VHD.XZ',
    VHDX_XZ: 'VHDX.XZ',
    RAW: 'RAW',
    RAW_XZ: 'RAW.XZ',
    OVA: 'OVA',
    QCOW2: 'QCOW2',
    '7Z': '7Z',
    ZIP: 'ZIP',
    ESD: 'ESD',
    INSTALLER: '工具',
  };
  return labels[raw] || '';
}

function matchRank(source) {
  return { exact_version_arch: 4, exact_version_arch_for_selected_files: 4, current_release_arch: 4,
    exact_version: 3, exact_service_pack_update: 3, version_matches_originality_unverified: 3,
    family_collection: 2, search_candidate: 1 }[source.match] || 0;
}

function priority(source) {
  const match = matchRank(source);
  const checked = ['page_accessible', 'headers_accessible', 'metadata_verified', 'search_metadata_verified'].includes(source.verification?.status)
    || /verified|matched/.test(source.verification?.status || '');
  const kind = { official_media: 5, mirror: 4, uup_build: 4, exact_release_page: 3, account_portal: 3, installer_components: 2, archive_collection: 1, search_page: 0 }[source.kind] || 0;
  return match * 100 + Number(checked) * 10 + kind;
}

function compareSources(a, b, language) {
  return matchRank(b) - matchRank(a)
    || languageRank(inferSourceLanguage(a), language) - languageRank(inferSourceLanguage(b), language)
    || priority(b) - priority(a);
}

const zhTwLabels = {
  ubuntu: 'Ubuntu 官方',
  ubuntukylin: '優麒麟官方',
  openkylin: '開放麒麟官方',
  kylinos: '銀河麒麟官方',
  fnos: '飛牛官方',
  aliyun: '阿里雲',
  tuna: '清華大學',
  bfsu: '北京外國語大學',
  ustc: '中科大',
  nju: '南京大學',
  sjtu: '上海交大',
  zju: '浙江大學',
  hust: '華中科大',
  iscas: '中科院軟體所',
  huawei: '華為雲',
  tencent: '騰訊雲',
  netease: '網易鏡像',
  lzu: '蘭州大學',
  pku: '北京大學',
  princeton: '普林斯頓大學',
  umu: '於默奧大學',
  nchc: 'NCHC 國網中心',
};

const enLabels = {
  ubuntu: 'Ubuntu official',
  debian: 'Debian official',
  linuxmint: 'Linux Mint official',
  kali: 'Kali official',
  fedora: 'Fedora official',
  centos: 'CentOS official',
  redhat: 'Red Hat official',
  rocky: 'Rocky Linux official',
  alma: 'AlmaLinux official',
  arch: 'Arch Linux official',
  manjaro: 'Manjaro official',
  nixos: 'NixOS official',
  opensuse: 'openSUSE official',
  alpine: 'Alpine official',
  freebsd: 'FreeBSD official',
  deepin: 'deepin official',
  openeuler: 'openEuler official',
  ubuntukylin: 'Ubuntu Kylin official',
  openkylin: 'openKylin official',
  kylinos: 'KylinOS official',
  openwrt: 'OpenWrt official',
  istoreos: 'iStoreOS official',
  fnos: 'fnOS official',
  truenas: 'TrueNAS official',
  unraid: 'Unraid official',
  blissos: 'Bliss OS official',
  lineageos: 'LineageOS official',
  'android-x86': 'Android-x86 official',
  google: 'Google official',
  fydeos: 'FydeOS official',
  openfyde: 'openFyde official',
  aliyun: 'Alibaba Cloud',
  tuna: 'Tsinghua University',
  bfsu: 'BFSU',
  ustc: 'USTC',
  nju: 'Nanjing University',
  sjtu: 'SJTU',
  zju: 'Zhejiang University',
  hust: 'HUST',
  iscas: 'ISCAS',
  huawei: 'Huawei Cloud',
  tencent: 'Tencent Cloud',
  netease: 'NetEase Mirror',
  lzu: 'Lanzhou University',
  pku: 'Peking University',
  princeton: 'Princeton University',
  umu: 'Umeå University',
  nchc: 'NCHC',
};

function resolveVariantLabel(variantLabel, ui) {
  if (!variantLabel) return '';
  if (typeof variantLabel === 'string') return variantLabel;
  if (ui === 'zh-TW') return variantLabel['zh-TW'] || variantLabel['zh-CN'] || variantLabel.en || '';
  if (ui === 'en') return variantLabel.en || variantLabel['zh-CN'] || '';
  return variantLabel['zh-CN'] || variantLabel.en || '';
}

function localizedProviderLabel(provider, language) {
  const baseId = provider.baseId || provider.id;
  const ui = interfaceLanguage(language);
  let baseLabel = provider.label;
  if (baseId === 'microsoft') baseLabel = 'Microsoft';
  else if (ui === 'zh-TW') baseLabel = zhTwLabels[baseId] || provider.label;
  else if (ui === 'en') baseLabel = enLabels[baseId] || provider.label;
  const suffix = resolveVariantLabel(provider.variantLabel, ui);
  return suffix ? `${baseLabel} (${suffix})` : baseLabel;
}

export function selectImageSources(sources = [], { language = 'zh-CN', uiLanguage = language } = {}) {
  const selected = new Map();
  for (const base of sources) {
    if (!isEligibleSource(base)) continue;
    const alternatives = base.variants?.length ? base.variants.map(variant => ({ ...base, ...variant, variants: undefined })) : [base];
    for (const source of alternatives) {
      if (!isEligibleSource(source)) continue;
      const provider = sourceProvider(source);
      const previous = selected.get(provider.id);
      if (!previous || compareSources(source, previous, language) < 0) {
        selected.set(provider.id, {
          ...source,
          language: inferSourceLanguage(source),
          provider: provider.id,
          displayLabel: localizedProviderLabel(provider, uiLanguage),
        });
      }
    }
  }
  return [...selected.values()].sort((a, b) => compareSources(a, b, language));
}
