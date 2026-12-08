import catalog from './catalog.json' with { type: 'json' };
import imageSources from './image-sources.json' with { type: 'json' };
import previews from './system-previews.json' with { type: 'json' };
import { getHyperVProfile } from './os-hyperv-profiles.js';
import { isEligibleSource, selectImageSources, sourceHref, sourceProvider } from './image-source-selection.js';
import { inferSourceLanguage } from './languages.js';

const WINDOWS_SECURE_BOOT_TEMPLATE_ID = '1734c6e8-3154-4dda-ba5f-a874cc483422';
const UEFI_CA_SECURE_BOOT_TEMPLATE_ID = '272e7447-90a4-4563-a4b9-8e4ab00526ce';

const CATEGORY_ID_BY_ICON = {
  windows: 'windows',
  ubuntu: 'ubuntu',
  debian: 'debian',
  linuxmint: 'linux-mint',
  kali: 'kali',
  fedora: 'fedora',
  centos: 'centos',
  rhel: 'rhel',
  rockylinux: 'rocky-linux',
  almalinux: 'alma-linux',
  archlinux: 'arch-linux',
  manjaro: 'manjaro',
  nixos: 'nixos',
  opensuse: 'opensuse',
  alpine: 'alpine',
  freebsd: 'freebsd',
  deepin: 'deepin',
  openeuler: 'open-euler',
  kylin: 'kylin',
  openwrt: 'openwrt',
  istoreos: 'istoreos',
  fnos: 'fnos',
  truenas: 'truenas',
  unraid: 'unraid',
  android: 'android',
  chromeos: 'chromeos',
  fydeos: 'fydeos',
};

export function getCategoryId(iconOrFamily, categoryName = '') {
  const key = String(iconOrFamily || '').trim().toLowerCase();
  const id = CATEGORY_ID_BY_ICON[key];
  if (!id) {
    throw new Error(`Unmapped OS category icon "${iconOrFamily}" for category "${categoryName}".`);
  }
  return id;
}

export function buildHyperVDefaults(version, categoryId, architecture) {
  const profile = getHyperVProfile(version, architecture);
  const generation = profile.vmGeneration;
  const isWindows = categoryId === 'windows';
  return {
    generation,
    secureBootTemplate: generation === 2
      ? (isWindows ? 'MicrosoftWindows' : 'MicrosoftUEFICertificateAuthority')
      : null,
    secureBootTemplateId: generation === 2
      ? (isWindows ? WINDOWS_SECURE_BOOT_TEMPLATE_ID : UEFI_CA_SECURE_BOOT_TEMPLATE_ID)
      : null,
    minimumMemoryMiB: isWindows ? 2048 : 512,
  };
}

function compactVariantOption(alt, baseCheckedOn) {
  const href = sourceHref(alt);
  const entry = {
    href,
    language: inferSourceLanguage(alt),
  };
  if (alt.url && alt.url !== href) entry.url = alt.url;
  if (alt.direct_download_url && alt.direct_download_url !== href && alt.direct_download_url !== alt.url) {
    entry.directUrl = alt.direct_download_url;
  }
  if (alt.origin_provider) entry.originProvider = alt.origin_provider;
  if (alt.kind) entry.kind = alt.kind;
  if (alt.match) entry.match = alt.match;
  if (alt.media_format) entry.mediaFormat = alt.media_format;
  if (alt.media_role) entry.mediaRole = alt.media_role;
  if (alt.auth_required) entry.authRequired = true;
  if (alt.declared_file?.name) entry.fileName = alt.declared_file.name;
  if (alt.declared_file?.sha256) entry.sha256 = alt.declared_file.sha256;
  if (alt.verification?.status) {
    const v = { status: alt.verification.status };
    if (alt.verification.checked_on && alt.verification.checked_on !== baseCheckedOn) {
      v.checkedOn = alt.verification.checked_on;
    }
    entry.verification = v;
  }
  return entry;
}

function summarizeSelectedSources(eligibleCandidates, categoryCheckedOn) {
  const selectedSources = selectImageSources(eligibleCandidates);

  // Index all distinct alternatives per provider so multi-language switching keeps full fidelity
  // without duplicating single-variant Linux mirror entries across every version JSON.
  const alternativesByProvider = new Map();
  for (const base of eligibleCandidates) {
    const items = base.variants?.length
      ? base.variants.map(variant => ({ ...base, ...variant, variants: undefined }))
      : [base];
    for (const item of items) {
      if (!isEligibleSource(item)) continue;
      const providerId = sourceProvider(item).id;
      let list = alternativesByProvider.get(providerId);
      if (!list) {
        list = [];
        alternativesByProvider.set(providerId, list);
      }
      const key = `${sourceHref(item)}|${inferSourceLanguage(item)}|${item.match || ''}`;
      if (!list.some(existing => existing._dedupKey === key)) {
        list.push({ ...item, _dedupKey: key });
      }
    }
  }

  return selectedSources.map(source => {
    const href = sourceHref(source);
    const summary = {
      provider: source.provider,
      label: source.displayLabel,
      href,
      kind: source.kind,
      match: source.match,
      language: source.language,
      verification: {
        status: source.verification?.status || 'not_checked',
        ...(source.verification?.checked_on && source.verification.checked_on !== categoryCheckedOn
          ? { checkedOn: source.verification.checked_on }
          : {}),
      },
    };
    if (source.url && source.url !== href) summary.url = source.url;
    if (source.direct_download_url && source.direct_download_url !== href && source.direct_download_url !== source.url) {
      summary.directUrl = source.direct_download_url;
    }
    if (source.source_page_url && source.source_page_url !== href && source.source_page_url !== source.url) {
      summary.sourcePageUrl = source.source_page_url;
    }
    if (source.origin_provider) summary.originProvider = source.origin_provider;
    if (source.media_format) summary.mediaFormat = source.media_format;
    if (source.media_role) summary.mediaRole = source.media_role;
    if (source.auth_required) summary.authRequired = true;
    if (source.variant_slot) summary.variantSlot = source.variant_slot;
    if (source.variant_label) summary.variantLabel = source.variant_label;
    if (source.declared_file?.sha256) summary.sha256 = source.declared_file.sha256;
    if (source.declared_file?.name) summary.fileName = source.declared_file.name;

    const alts = alternativesByProvider.get(source.provider) || [];
    if (alts.length > 1) {
      summary.variants = alts.map(alt => compactVariantOption(alt, categoryCheckedOn));
    }
    return summary;
  });
}

function normalizeDisplayArchitectures(record) {
  return Array.isArray(record.architectures) && record.architectures.length > 0
    ? record.architectures
    : [];
}

function resolveDefaultArchitecture(record) {
  const architectures = normalizeDisplayArchitectures(record);
  if (record.default_architecture && architectures.includes(record.default_architecture)) {
    return record.default_architecture;
  }
  return architectures[0] || 'default';
}

export function buildOsApiIndex() {
  const categories = [];
  const versions = [];

  for (const category of catalog.categories) {
    const categoryId = getCategoryId(category.icon, category.name);
    let versionCount = 0;

    for (const group of category.groups) {
      for (const record of group.devices) {
        versionCount += 1;
        const enriched = { ...record, family: category.name, familyIcon: category.icon, branch: group.name };
        const defaultArch = resolveDefaultArchitecture(record);
        const profile = getHyperVProfile(enriched, defaultArch);

        const entry = {
          id: record.codename,
          name: record.name,
          categoryId,
          group: group.name,
          groupKey: group.key,
          architectures: normalizeDisplayArchitectures(record),
          defaultArchitecture: defaultArch,
          hyperv: buildHyperVDefaults(enriched, categoryId, defaultArch),
          pagePath: `/os/${record.codename}/`,
        };
        if (record.release_version) entry.releaseVersion = record.release_version;
        if (record.build_number !== undefined) entry.buildNumber = record.build_number;
        if (record.release_date) entry.releaseDate = record.release_date;
        if (record.architecture_channels) entry.architectureChannels = record.architecture_channels;
        if (profile.summary) entry.summary = profile.summary;

        versions.push(entry);
      }
    }

    categories.push({
      id: categoryId,
      name: category.name,
      icon: category.icon,
      versionCount,
      detailPath: `/api/os/${categoryId}.json`,
    });
  }

  const aliases = [
    ...(catalog.version_aliases || []).map(alias => ({
      id: alias.codename,
      baseVersionId: alias.base_version_id,
      ...(alias.architecture ? { architecture: alias.architecture } : {}),
      kind: 'version',
    })),
    ...(catalog.architecture_aliases || []).map(alias => ({
      id: alias.codename,
      baseVersionId: alias.base_version_id,
      ...(alias.architecture ? { architecture: alias.architecture } : {}),
      kind: 'architecture',
    })),
  ];

  return {
    schemaVersion: 1,
    checkedOn: imageSources.checked_on || catalog.checked_on,
    totalCategories: categories.length,
    totalVersions: versions.length,
    totalRoutes: catalog.route_total,
    categories,
    versions,
    aliases,
  };
}

export function buildOsCategoryPayload(categoryId) {
  const category = catalog.categories.find(item => getCategoryId(item.icon, item.name) === categoryId);
  if (!category) {
    throw new Error(`Unknown OS category "${categoryId}".`);
  }

  const checkedOn = imageSources.checked_on || catalog.checked_on;
  const versions = [];
  for (const group of category.groups) {
    for (const record of group.devices) {
      const enriched = { ...record, family: category.name, familyIcon: category.icon, branch: group.name };
      const architectures = normalizeDisplayArchitectures(record);
      const panelsList = architectures.length > 0 ? architectures : ['default'];
      const defaultArch = resolveDefaultArchitecture(record);
      const baseProfile = getHyperVProfile(enriched, defaultArch);
      const versionPreviews = previews[record.codename] || {};
      const versionSources = imageSources.records[record.codename] || {};

      const panels = {};
      for (const architecture of panelsList) {
        const eligibleCandidates = (versionSources[architecture] || []).filter(isEligibleSource);
        const panelPreview = versionPreviews[architecture] || {};
        const hyperv = buildHyperVDefaults(enriched, categoryId, architecture);
        const panelProfile = getHyperVProfile(enriched, architecture);

        panels[architecture] = {
          hyperv,
          preview: {
            image: panelPreview.image || null,
            width: panelPreview.image_width || panelProfile.captureWidth,
            height: panelPreview.image_height || panelProfile.captureHeight,
          },
          sources: summarizeSelectedSources(eligibleCandidates, checkedOn),
        };
      }

      const item = {
        id: record.codename,
        name: record.name,
        group: group.name,
        groupKey: group.key,
        architectures,
        defaultArchitecture: defaultArch,
        pagePath: `/os/${record.codename}/`,
        panels,
      };
      if (record.release_version) item.releaseVersion = record.release_version;
      if (record.build_number !== undefined) item.buildNumber = record.build_number;
      if (record.release_date) item.releaseDate = record.release_date;
      if (record.architecture_channels) item.architectureChannels = record.architecture_channels;
      if (baseProfile.summary) item.summary = baseProfile.summary;

      versions.push(item);
    }
  }

  return {
    schemaVersion: 1,
    checkedOn,
    category: {
      id: categoryId,
      name: category.name,
      icon: category.icon,
      detailPath: `/api/os/${categoryId}.json`,
    },
    versions,
  };
}

export function listOsCategoryIds() {
  return catalog.categories.map(category => getCategoryId(category.icon, category.name));
}

export function buildOsNavigationPayload() {
  const categories = catalog.categories.map(category => ({
    id: getCategoryId(category.icon, category.name),
    name: category.name,
    icon: category.icon,
    groups: category.groups.map(group => {
      const entry = {
        key: group.key,
        name: group.name,
        devices: group.devices.map(record => {
          const item = {
            id: record.codename,
            name: record.name,
          };
          const arch = Array.isArray(record.architectures) && record.architectures.length > 0
            ? record.architectures.join(' ')
            : record.architecture;
          if (arch) item.arch = arch;
          return item;
        }),
      };
      if (group.primary_ids) entry.primaryIds = group.primary_ids;
      if (group.collections) {
        entry.collections = group.collections.map(collection => ({
          key: collection.key,
          name: collection.name,
          versionIds: collection.version_ids,
          ...(collection.navigation ? { navigation: collection.navigation } : {}),
        }));
      }
      if (group.navigation) entry.navigation = group.navigation;
      return entry;
    }),
  }));

  return {
    schemaVersion: 1,
    checkedOn: catalog.checked_on,
    categories,
  };
}
