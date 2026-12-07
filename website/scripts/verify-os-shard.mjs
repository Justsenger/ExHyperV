import { readFile, access } from 'node:fs/promises';
import path from 'node:path';
import { pathToFileURL } from 'node:url';
import { isBlockedSource } from '../src/data/image-source-policy.js';
import { selectImageSources, isEligibleSource } from '../src/data/image-source-selection.js';

const ISO_DATE = /^\d{4}-\d{2}-\d{2}$/;
const SLUG_RE = /^[a-z0-9]+(?:-[a-z0-9]+)*$/;
const SHA256_RE = /^[0-9a-fA-F]{64}$/;
const FORBIDDEN_UI_PUNCT = /[；;·]/;

const ALLOWED_ARCHS = new Set(['x86', 'x64', 'arm64']);
const ALLOWED_LIFECYCLES = new Set(['active', 'lts', 'rolling', 'eol_classic']);
const ALLOWED_KINDS = new Set([
  'official_media',
  'mirror',
  'exact_release_page',
  'installer_components',
  'archive_collection',
  'search_page',
  'account_portal',
]);
const ALLOWED_MATCHES = new Set([
  'exact_version_arch',
  'exact_version_arch_for_selected_files',
  'current_release_arch',
  'exact_version',
  'family_collection',
  'search_candidate',
  'wrong_architecture',
  'wrong_release',
  'not_full_install_media',
  'modified_media',
]);
const INELIGIBLE_MATCHES = new Set([
  'wrong_architecture',
  'wrong_release',
  'not_full_install_media',
  'modified_media',
]);
const ALLOWED_FORMATS = new Set([
  'ISO', 'IMG_GZ', 'IMG_XZ', 'IMG_ZIP', 'IMG',
  'VHD', 'VHDX', 'VHD_XZ', 'VHDX_XZ', 'RAW', 'RAW_XZ', 'OVA', 'QCOW2',
  '7Z', 'ZIP', 'ESD', 'INSTALLER', 'PORTAL',
]);
const ALLOWED_ROLES = new Set([
  'full_install_iso',
  'live_install_iso',
  'netinst_iso',
  'vm_disk_image',
  'raw_disk_image',
  'installation_components',
  'usb_archive',
  'account_portal',
]);
const ALLOWED_STATUSES = new Set([
  'page_accessible',
  'headers_accessible',
  'metadata_verified',
  'metadata_matched',
  'login_or_blocked',
  'inaccessible',
  'unavailable',
  'not_checked',
]);
const ALLOWED_METHODS = new Set([
  'head', 'get_page', 'get_prefix', 'api_metadata', 'manual_review',
]);

// Disallow personal cloud lockers and unofficial repack hosts for newly collected shards.
const EXTRA_BLOCKED_DOMAINS = [
  'pan.baidu.com',
  'yun.baidu.com',
  '123pan.com',
  '123684.com',
  '123865.com',
  '123912.com',
  'lanzou.com',
  'lanzoui.com',
  'lanzoux.com',
  'lanzouv.com',
  'pan.quark.cn',
  'alipan.com',
  'aliyundrive.com',
  'mega.nz',
  'mediafire.com',
  '1fichier.com',
  'rapidgator.net',
  'turbobit.net',
  'olarila.com',
  'cloud.189.cn',
  'share.weiyun.com',
];

const EXCLUDED_TARGET_RE = /(?:^|[/._+-])(?:raspi|rpi[0-9]?|armhf|armel|armv[567]|ppc64(?:el|le)?|powerpc|s390x?|riscv(?:32|64)?|loongarch(?:64)?|mips(?:el|64)?|sparc(?:64)?|sunxi|rockchip|mediatek|mt798\d|ath79|ipq\d+|bcm27\d+|ramips|kirkwood|omap|tegra|pine64|orangepi|nanopi)(?:$|[/._+-])/i;

function isValidHttpUrl(value) {
  if (typeof value !== 'string' || !value.trim()) return false;
  try {
    const parsed = new URL(value);
    return parsed.protocol === 'http:' || parsed.protocol === 'https:';
  } catch {
    return false;
  }
}

function matchesExtraBlockedDomain(value) {
  if (!value) return null;
  try {
    const host = new URL(value).hostname.toLowerCase();
    return EXTRA_BLOCKED_DOMAINS.find(domain => host === domain || host.endsWith(`.${domain}`)) || null;
  } catch {
    return 'invalid-url';
  }
}

async function fileExists(filePath) {
  try {
    await access(filePath);
    return true;
  } catch {
    return false;
  }
}

async function readJson(filePath, errors) {
  try {
    const raw = await readFile(filePath, 'utf8');
    return JSON.parse(raw.replace(/^\uFEFF/, ''));
  } catch (error) {
    errors.push(`无法解析 JSON ${filePath}: ${error.message}`);
    return null;
  }
}

export async function loadManifest(websiteRoot) {
  const manifestPath = path.join(websiteRoot, 'src/data/os-shards/manifest.json');
  const raw = await readFile(manifestPath, 'utf8');
  return JSON.parse(raw);
}

export async function verifyManifestSyncWithCore(websiteRoot, manifest) {
  const errors = [];
  const csPath = path.resolve(websiteRoot, '..', manifest.source_of_truth);
  if (!(await fileExists(csPath))) {
    return [`找不到 Core 权威白名单文件: ${csPath}`];
  }
  const csText = await readFile(csPath, 'utf8');
  const blockMatch = csText.match(/SupportedTypes\s*=\s*Array\.AsReadOnly\(new\[\]\s*\{([\s\S]*?)\}\);/);
  if (!blockMatch) {
    return [`无法从 ${manifest.source_of_truth} 解析 SupportedTypes`];
  }
  const coreTypes = [...blockMatch[1].matchAll(/"([^"]+)"/g)].map(m => m[1]);
  const manifestTypes = [
    ...manifest.baseline.map(x => x.os_type),
    ...manifest.skipped.map(x => x.os_type),
    ...manifest.shards.map(x => x.os_type),
  ];
  const coreSet = new Set(coreTypes);
  const manifestSet = new Set(manifestTypes);
  if (manifestTypes.length !== manifestSet.size) {
    errors.push('manifest.json 中存在重复的 os_type');
  }
  for (const t of coreSet) {
    if (!manifestSet.has(t)) errors.push(`manifest.json 缺少 Core 中的系统: ${t}`);
  }
  for (const t of manifestSet) {
    if (!coreSet.has(t)) errors.push(`manifest.json 包含 Core 中不存在的系统: ${t}`);
  }
  const shardIds = manifest.shards.map(x => x.id);
  if (new Set(shardIds).size !== shardIds.length) {
    errors.push('manifest.json 中存在重复的 shard id');
  }
  return errors;
}

export async function loadBaselineCodenames(websiteRoot) {
  const catalogPath = path.join(websiteRoot, 'src/data/catalog.json');
  const catalog = JSON.parse(await readFile(catalogPath, 'utf8'));
  const names = new Set();
  for (const cat of catalog.categories || []) {
    if (cat.name !== 'Windows' && cat.name !== 'Ubuntu') continue;
    for (const g of cat.groups || []) {
      for (const d of g.devices || []) names.add(d.codename);
    }
  }
  for (const alias of [...(catalog.version_aliases || []), ...(catalog.architecture_aliases || [])]) {
    names.add(alias.codename);
  }
  return names;
}

function validateVerification(verification, ctx, errors, warnings) {
  if (!verification || typeof verification !== 'object') {
    errors.push(`${ctx}: 缺少 verification 对象`);
    return;
  }
  if (!ALLOWED_STATUSES.has(verification.status)) {
    errors.push(`${ctx}: verification.status 非法 (${verification.status})`);
  }
  if (verification.status === 'not_checked') {
    warnings.push(`${ctx}: verification.status 为 not_checked，请尽量完成页面或 HEAD 探测`);
  }
  if (!ISO_DATE.test(String(verification.checked_on || ''))) {
    errors.push(`${ctx}: verification.checked_on 必须是 YYYY-MM-DD (${verification.checked_on})`);
  }
  if (verification.http_status !== undefined && verification.http_status !== null && !Number.isInteger(verification.http_status)) {
    errors.push(`${ctx}: verification.http_status 必须为整数或 null`);
  }
  if (verification.method !== undefined && !ALLOWED_METHODS.has(verification.method)) {
    errors.push(`${ctx}: verification.method 非法 (${verification.method})`);
  }
  if (verification.final_url !== undefined && !isValidHttpUrl(verification.final_url)) {
    errors.push(`${ctx}: verification.final_url 不是有效 HTTP(S) URL`);
  }
}

function validateCandidate(candidate, shardDef, arch, ctx, errors, warnings, options) {
  if (!candidate || typeof candidate !== 'object') {
    errors.push(`${ctx}: 候选条目必须是对象`);
    return;
  }
  if (typeof candidate.label !== 'string' || !candidate.label.trim()) {
    errors.push(`${ctx}: 缺少 label`);
  } else if (FORBIDDEN_UI_PUNCT.test(candidate.label)) {
    errors.push(`${ctx}: label 含禁用标点 (； / ; / ·): ${candidate.label}`);
  }
  if (candidate.variant_slot !== undefined) {
    if (!SLUG_RE.test(String(candidate.variant_slot))) {
      errors.push(`${ctx}: variant_slot 必须是小写连字符 slug (${candidate.variant_slot})`);
    }
    if (!candidate.variant_label) {
      errors.push(`${ctx}: 设置 variant_slot 时必须提供 variant_label`);
    }
  }
  if (candidate.variant_label !== undefined) {
    if (typeof candidate.variant_label === 'string') {
      if (!candidate.variant_label.trim() || FORBIDDEN_UI_PUNCT.test(candidate.variant_label)) {
        errors.push(`${ctx}: variant_label 非法或含禁用标点 (${candidate.variant_label})`);
      }
    } else if (candidate.variant_label && typeof candidate.variant_label === 'object') {
      for (const [langKey, val] of Object.entries(candidate.variant_label)) {
        if (!['zh-CN', 'en'].includes(langKey) || typeof val !== 'string' || !val.trim() || FORBIDDEN_UI_PUNCT.test(val)) {
          errors.push(`${ctx}: variant_label.${langKey} 非法或含禁用标点`);
        }
      }
    } else {
      errors.push(`${ctx}: variant_label 必须是字符串或多语言对象`);
    }
  }
  if (!isValidHttpUrl(candidate.url)) {
    errors.push(`${ctx}: url 非法 (${candidate.url})`);
  }
  for (const urlField of ['source_page_url', 'direct_download_url', 'checksum_url']) {
    if (candidate[urlField] !== undefined && !isValidHttpUrl(candidate[urlField])) {
      errors.push(`${ctx}: ${urlField} 非法 (${candidate[urlField]})`);
    }
  }
  const allUrls = [
    candidate.url,
    candidate.source_page_url,
    candidate.direct_download_url,
    candidate.checksum_url,
    candidate.verification?.final_url,
  ].filter(Boolean);

  if (isBlockedSource(candidate)) {
    errors.push(`${ctx}: 命中主站黑名单策略 (image-source-policy.js): ${candidate.url}`);
  }
  for (const u of allUrls) {
    const blocked = matchesExtraBlockedDomain(u);
    const allowBaiduArchive = shardDef.allow_official_cloud_archives && (blocked === 'pan.baidu.com' || blocked === 'yun.baidu.com');
    if (blocked && !allowBaiduArchive) errors.push(`${ctx}: 禁止使用个人网盘或黑名单域名 (${blocked}): ${u}`);
    if (u.startsWith('http://') && !candidate.http_reason) {
      const msg = `${ctx}: 使用了明文 http:// 且未提供 http_reason: ${u}`;
      if (options.strictHttp) errors.push(msg);
      else warnings.push(msg);
    }
    try {
      const pathname = decodeURIComponent(new URL(u).pathname);
      if (candidate.display_eligible !== false && !shardDef.allow_board_targets && EXCLUDED_TARGET_RE.test(pathname)) {
        errors.push(`${ctx}: URL 疑似包含已排除的板卡或非通用架构标识: ${u}`);
      }
    } catch {
      // Already handled by URL check.
    }
  }

  if (!ALLOWED_KINDS.has(candidate.kind)) {
    errors.push(`${ctx}: kind 非法 (${candidate.kind})`);
  }
  if (candidate.kind === 'mirror' && candidate.source_page_url && isValidHttpUrl(candidate.url) && isValidHttpUrl(candidate.source_page_url)) {
    const urlHost = new URL(candidate.url).hostname.toLowerCase();
    const pageHost = new URL(candidate.source_page_url).hostname.toLowerCase();
    if (urlHost !== pageHost) {
      errors.push(`${ctx}: mirror 候选的 source_page_url (${pageHost}) 必须与 url (${urlHost}) 同域`);
    }
  }
  if (!ALLOWED_MATCHES.has(candidate.match)) {
    errors.push(`${ctx}: match 非法 (${candidate.match})`);
  }
  if (INELIGIBLE_MATCHES.has(candidate.match) && candidate.display_eligible !== false) {
    errors.push(`${ctx}: match=${candidate.match} 的候选必须设置 display_eligible: false`);
  }
  if (!ALLOWED_FORMATS.has(candidate.media_format)) {
    errors.push(`${ctx}: media_format 非法 (${candidate.media_format})`);
  }
  if (!ALLOWED_ROLES.has(candidate.media_role)) {
    errors.push(`${ctx}: media_role 非法 (${candidate.media_role})`);
  }
  if (typeof candidate.auth_required !== 'boolean') {
    errors.push(`${ctx}: auth_required 必须是布尔值`);
  }
  if (shardDef.require_auth_portal && candidate.display_eligible !== false) {
    if (!candidate.auth_required) {
      errors.push(`${ctx}: ${shardDef.os_type} 的公开展示入口必须标记 auth_required: true`);
    }
    if (candidate.media_role !== 'account_portal' && candidate.kind !== 'account_portal') {
      warnings.push(`${ctx}: ${shardDef.os_type} 建议使用 kind/media_role="account_portal"`);
    }
  }
  if (candidate.sha256 !== undefined) {
    if (!SHA256_RE.test(candidate.sha256)) {
      errors.push(`${ctx}: sha256 格式非法（需 64 位十六进制）`);
    }
    if (!candidate.checksum_url) {
      errors.push(`${ctx}: 提供 sha256 时必须同时给出官方 checksum_url`);
    }
  }
  if (candidate.declared_file !== undefined) {
    if (!candidate.declared_file || typeof candidate.declared_file.name !== 'string' || !candidate.declared_file.name.trim()) {
      errors.push(`${ctx}: declared_file.name 不能为空`);
    }
    if (candidate.declared_file?.architecture && candidate.declared_file.architecture !== arch) {
      errors.push(`${ctx}: declared_file.architecture (${candidate.declared_file.architecture}) 与面板架构 (${arch}) 不一致`);
    }
    if (candidate.declared_file?.size_bytes !== undefined && (!Number.isInteger(candidate.declared_file.size_bytes) || candidate.declared_file.size_bytes <= 0)) {
      errors.push(`${ctx}: declared_file.size_bytes 必须是正整数`);
    }
  }
  validateVerification(candidate.verification, ctx, errors, warnings);

  if (!Array.isArray(candidate.evidence_urls) || candidate.evidence_urls.length === 0) {
    errors.push(`${ctx}: evidence_urls 必须是非空数组`);
  } else {
    for (const ev of candidate.evidence_urls) {
      if (!isValidHttpUrl(ev)) errors.push(`${ctx}: evidence_urls 含无效 URL (${ev})`);
    }
  }

  if (candidate.variants !== undefined) {
    if (!Array.isArray(candidate.variants) || candidate.variants.length === 0) {
      errors.push(`${ctx}: variants 若存在必须是非空数组`);
    } else {
      const seenLangs = new Set();
      candidate.variants.forEach((variant, idx) => {
        const vCtx = `${ctx}.variants[${idx}]`;
        if (!variant || !isValidHttpUrl(variant.url)) {
          errors.push(`${vCtx}: url 非法`);
        }
        if (variant?.source_page_url !== undefined && !isValidHttpUrl(variant.source_page_url)) {
          errors.push(`${vCtx}: source_page_url 非法`);
        }
        if (variant && isBlockedSource(variant)) {
          errors.push(`${vCtx}: 命中黑名单策略`);
        }
        const blocked = matchesExtraBlockedDomain(variant?.url);
        if (blocked) errors.push(`${vCtx}: 禁止使用个人网盘或黑名单域名 (${blocked})`);
        if (variant?.language) {
          if (seenLangs.has(variant.language)) {
            errors.push(`${vCtx}: 重复的 language (${variant.language})`);
          }
          seenLangs.add(variant.language);
        }
        if (variant?.declared_file?.architecture && variant.declared_file.architecture !== arch) {
          errors.push(`${vCtx}: declared_file.architecture 与面板架构 (${arch}) 不一致`);
        }
        if (variant?.sha256 !== undefined) {
          if (!SHA256_RE.test(variant.sha256)) errors.push(`${vCtx}: sha256 格式非法`);
          if (!variant.checksum_url && !candidate.checksum_url) {
            errors.push(`${vCtx}: 提供 sha256 时必须提供 checksum_url`);
          }
        }
        if (variant?.verification) {
          validateVerification(variant.verification, vCtx, errors, warnings);
        }
      });
    }
  }
}

export async function verifySingleShard(websiteRoot, shardDef, baselineCodenames, options = {}) {
  const shardDir = path.join(websiteRoot, 'src/data/os-shards', shardDef.id);
  const catalogPath = path.join(shardDir, 'catalog.json');
  const sourcesPath = path.join(shardDir, 'sources.json');
  const evidencePath = path.join(shardDir, 'evidence.json');

  const exists = await Promise.all([
    fileExists(catalogPath),
    fileExists(sourcesPath),
    fileExists(evidencePath),
  ]);
  if (exists.every(x => !x)) {
    return { id: shardDef.id, status: 'missing', errors: [], warnings: [], codenames: [], stats: null };
  }

  const errors = [];
  const warnings = [];
  if (!exists[0]) errors.push(`缺少 ${catalogPath}`);
  if (!exists[1]) errors.push(`缺少 ${sourcesPath}`);
  if (!exists[2]) errors.push(`缺少 ${evidencePath}`);
  if (errors.length) {
    return { id: shardDef.id, status: 'failed', errors, warnings, codenames: [], stats: null };
  }

  const [catalog, sources, evidence] = await Promise.all([
    readJson(catalogPath, errors),
    readJson(sourcesPath, errors),
    readJson(evidencePath, errors),
  ]);
  if (!catalog || !sources || !evidence) {
    return { id: shardDef.id, status: 'failed', errors, warnings, codenames: [], stats: null };
  }

  for (const [label, doc] of [['catalog.json', catalog], ['sources.json', sources], ['evidence.json', evidence]]) {
    if (doc.schema_version !== 1) errors.push(`${label}: schema_version 必须为 1`);
    if (doc.os_id !== shardDef.id) errors.push(`${label}: os_id 必须为 "${shardDef.id}"，当前为 "${doc.os_id}"`);
    if (doc.os_type !== shardDef.os_type) errors.push(`${label}: os_type 必须为 "${shardDef.os_type}"，当前为 "${doc.os_type}"`);
    if (!ISO_DATE.test(String(doc.checked_on || ''))) errors.push(`${label}: checked_on 必须是 YYYY-MM-DD`);
  }

  const cat = catalog.category;
  const devices = [];
  const seenCodenames = new Set();
  const seenGroupKeys = new Set();

  if (!cat || typeof cat !== 'object') {
    errors.push('catalog.json: 缺少 category 对象');
  } else {
    if (typeof cat.name !== 'string' || !cat.name.trim()) {
      errors.push('catalog.json: category.name 不能为空');
    } else if (FORBIDDEN_UI_PUNCT.test(cat.name)) {
      errors.push(`catalog.json: category.name 含禁用标点: ${cat.name}`);
    }
    if (cat.icon !== shardDef.icon) {
      errors.push(`catalog.json: category.icon 应为 "${shardDef.icon}"，当前为 "${cat.icon}"`);
    }
    if (!Array.isArray(cat.groups) || cat.groups.length === 0) {
      errors.push('catalog.json: category.groups 必须是非空数组');
    } else {
      for (const group of cat.groups) {
        if (!SLUG_RE.test(String(group.key || ''))) {
          errors.push(`catalog.json: group.key 非法 (${group.key})`);
        } else if (seenGroupKeys.has(group.key)) {
          errors.push(`catalog.json: 重复的 group.key (${group.key})`);
        } else {
          seenGroupKeys.add(group.key);
        }
        if (typeof group.name !== 'string' || !group.name.trim()) {
          errors.push(`catalog.json: group(${group.key}).name 不能为空`);
        } else if (FORBIDDEN_UI_PUNCT.test(group.name)) {
          errors.push(`catalog.json: group.name 含禁用标点: ${group.name}`);
        }
        if (!Array.isArray(group.devices) || group.devices.length === 0) {
          errors.push(`catalog.json: group(${group.key}).devices 必须是非空数组`);
          continue;
        }
        const groupIds = new Set();
        for (const device of group.devices) {
          const dCtx = `catalog:${device?.codename || 'unknown'}`;
          if (!device || typeof device !== 'object') {
            errors.push(`${dCtx}: device 必须是对象`);
            continue;
          }
          if (typeof device.name !== 'string' || !device.name.trim()) {
            errors.push(`${dCtx}: name 不能为空`);
          } else if (FORBIDDEN_UI_PUNCT.test(device.name)) {
            errors.push(`${dCtx}: name 含禁用标点: ${device.name}`);
          }
          if (!SLUG_RE.test(String(device.codename || ''))) {
            errors.push(`${dCtx}: codename 格式非法 (${device.codename})`);
          } else {
            if (device.codename !== shardDef.id && !device.codename.startsWith(`${shardDef.id}-`)) {
              errors.push(`${dCtx}: codename 必须以 "${shardDef.id}-" 开头（或等于 "${shardDef.id}"）`);
            }
            if (seenCodenames.has(device.codename)) {
              errors.push(`${dCtx}: 分片内存在重复 codename`);
            }
            if (baselineCodenames.has(device.codename)) {
              errors.push(`${dCtx}: 与现有 Windows/Ubuntu 基线或别名冲突`);
            }
            seenCodenames.add(device.codename);
            groupIds.add(device.codename);
          }
          if (typeof device.release_version !== 'string' || !device.release_version.trim()) {
            errors.push(`${dCtx}: 缺少 release_version`);
          }
          if (!ALLOWED_LIFECYCLES.has(device.lifecycle)) {
            errors.push(`${dCtx}: lifecycle 非法 (${device.lifecycle})`);
          }
          if (device.release_date !== undefined && device.release_date !== null) {
            if (!ISO_DATE.test(String(device.release_date))) {
              errors.push(`${dCtx}: release_date 必须是 YYYY-MM-DD 或 null (${device.release_date})`);
            }
          } else if (device.lifecycle !== 'rolling') {
            warnings.push(`${dCtx}: 非 rolling 版本建议补充 release_date`);
          }
          if (!isValidHttpUrl(device.source)) {
            errors.push(`${dCtx}: source 必须是有效 HTTP(S) URL`);
          }
          if (typeof device.evidence !== 'string' || !device.evidence.trim()) {
            errors.push(`${dCtx}: 缺少 evidence 说明标识`);
          }
          if (!Array.isArray(device.architectures) || device.architectures.length === 0) {
            errors.push(`${dCtx}: architectures 必须是非空数组`);
          } else {
            if (new Set(device.architectures).size !== device.architectures.length) {
              errors.push(`${dCtx}: architectures 含重复项`);
            }
            for (const arch of device.architectures) {
              if (!ALLOWED_ARCHS.has(arch)) {
                errors.push(`${dCtx}: 不允许的架构 "${arch}"（仅限 x86/x64/arm64）`);
              }
            }
            if (!device.architectures.includes(device.default_architecture)) {
              errors.push(`${dCtx}: default_architecture (${device.default_architecture}) 不在 architectures 中`);
            }
          }
          if (!device.architecture_sources || typeof device.architecture_sources !== 'object') {
            errors.push(`${dCtx}: 缺少 architecture_sources`);
          } else {
            for (const arch of device.architectures || []) {
              if (!isValidHttpUrl(device.architecture_sources[arch])) {
                errors.push(`${dCtx}: architecture_sources.${arch} 缺少有效 URL`);
              }
            }
          }
          devices.push(device);
        }
        if (group.primary_ids !== undefined) {
          if (!Array.isArray(group.primary_ids)) {
            errors.push(`catalog.json: group(${group.key}).primary_ids 必须是数组`);
          } else {
            for (const pid of group.primary_ids) {
              if (!groupIds.has(pid)) {
                errors.push(`catalog.json: group(${group.key}).primary_ids 包含未知 codename (${pid})`);
              }
            }
          }
        }
      }
    }
  }

  if (devices.length < (shardDef.min_versions ?? 1)) {
    warnings.push(`catalog.json: 版本数 (${devices.length}) 少于建议下限 (${shardDef.min_versions})`);
  }
  if (shardDef.max_recommended_versions && devices.length > shardDef.max_recommended_versions) {
    warnings.push(`catalog.json: 版本数 (${devices.length}) 超过建议上限 (${shardDef.max_recommended_versions})，请确认未铺开历史小版本/月度快照`);
  }

  // Validate sources.json parity and candidates
  let panelCount = 0;
  let candidateCount = 0;
  let eligibleCount = 0;
  let selectedCount = 0;
  let inaccessibleSelected = 0;
  let authRequiredSelected = 0;

  if (!sources.records || typeof sources.records !== 'object') {
    errors.push('sources.json: 缺少 records 对象');
  } else {
    for (const key of Object.keys(sources.records)) {
      if (!seenCodenames.has(key)) {
        errors.push(`sources.json: 存在 catalog.json 未定义的孤立记录 "${key}"`);
      }
    }
    for (const device of devices) {
      const rec = sources.records[device.codename];
      if (!rec || typeof rec !== 'object') {
        errors.push(`sources.json: 缺少版本 "${device.codename}"`);
        continue;
      }
      const allowedForDevice = new Set(device.architectures || []);
      for (const archKey of Object.keys(rec)) {
        if (!allowedForDevice.has(archKey)) {
          errors.push(`sources.json: "${device.codename}" 含未在 catalog.json 声明的架构 "${archKey}"`);
        }
      }
      for (const arch of device.architectures || []) {
        panelCount++;
        const list = rec[arch];
        if (!Array.isArray(list) || list.length === 0) {
          errors.push(`sources.json: 缺少 "${device.codename}/${arch}" 候选列表`);
          continue;
        }
        list.forEach((candidate, idx) => {
          candidateCount++;
          if (candidate?.display_eligible !== false) eligibleCount++;
          validateCandidate(candidate, shardDef, arch, `sources:${device.codename}/${arch}[${idx}]`, errors, warnings, options);
        });
        const hasValidUrls = list.every(c => c && isValidHttpUrl(c.url));
        if (hasValidUrls) {
          const selected = selectImageSources(list, { language: 'zh-CN' });
          selectedCount += selected.length;
          if (selected.length === 0) {
            warnings.push(`sources:${device.codename}/${arch}: 无任何可显示的候选来源（display_eligible 全为 false）`);
          }
          if (new Set(selected.map(s => s.provider)).size !== selected.length) {
            errors.push(`sources:${device.codename}/${arch}: selectImageSources 返回重复 provider`);
          }
          for (const s of selected) {
            if (!isEligibleSource(s)) {
              errors.push(`sources:${device.codename}/${arch}: 选出了不可展示来源`);
            }
            if (s.verification?.status === 'inaccessible' || s.verification?.status === 'unavailable') {
              inaccessibleSelected++;
            }
            if (s.auth_required) authRequiredSelected++;
          }
        }
      }
    }
  }

  // Validate evidence.json parity
  if (!Array.isArray(evidence.upstream_indexes) || evidence.upstream_indexes.length === 0) {
    errors.push('evidence.json: upstream_indexes 必须是非空 URL 数组');
  } else {
    for (const u of evidence.upstream_indexes) {
      if (!isValidHttpUrl(u)) errors.push(`evidence.json: upstream_indexes 含无效 URL (${u})`);
    }
  }
  if (!evidence.records || typeof evidence.records !== 'object') {
    errors.push('evidence.json: 缺少 records 对象');
  } else {
    for (const key of Object.keys(evidence.records)) {
      if (!seenCodenames.has(key)) {
        errors.push(`evidence.json: 存在孤立记录 "${key}"`);
      }
    }
    for (const device of devices) {
      const ev = evidence.records[device.codename];
      if (!ev || typeof ev !== 'object') {
        errors.push(`evidence.json: 缺少版本 "${device.codename}" 的佐证记录`);
        continue;
      }
      if (!isValidHttpUrl(ev.version_source)) {
        errors.push(`evidence:${device.codename}: version_source 必须是有效 URL`);
      }
      if (!Array.isArray(ev.architectures) || JSON.stringify([...ev.architectures].sort()) !== JSON.stringify([...(device.architectures || [])].sort())) {
        errors.push(`evidence:${device.codename}: architectures 与 catalog.json 不一致`);
      }
      if (!ev.media || typeof ev.media !== 'object') {
        errors.push(`evidence:${device.codename}: 缺少 media 映射`);
      } else {
        for (const arch of device.architectures || []) {
          const mediaList = ev.media[arch];
          if (!Array.isArray(mediaList) || mediaList.length === 0) {
            errors.push(`evidence:${device.codename}: media.${arch} 必须是非空 URL 数组`);
          } else {
            for (const u of mediaList) {
              if (!isValidHttpUrl(u)) errors.push(`evidence:${device.codename}: media.${arch} 含无效 URL (${u})`);
            }
          }
        }
      }
    }
  }
  if (evidence.excluded_items !== undefined) {
    if (!Array.isArray(evidence.excluded_items)) {
      errors.push('evidence.json: excluded_items 必须是数组');
    } else {
      evidence.excluded_items.forEach((item, idx) => {
        if (!item?.name || !item?.reason) {
          errors.push(`evidence.json: excluded_items[${idx}] 缺少 name 或 reason`);
        }
        if (item?.url !== undefined && !isValidHttpUrl(item.url)) {
          errors.push(`evidence.json: excluded_items[${idx}].url 非法`);
        }
      });
    }
  }

  return {
    id: shardDef.id,
    os_type: shardDef.os_type,
    thread: shardDef.thread,
    status: errors.length ? 'failed' : 'passed',
    errors,
    warnings,
    codenames: [...seenCodenames],
    stats: {
      groups: cat?.groups?.length || 0,
      versions: devices.length,
      panels: panelCount,
      candidates: candidateCount,
      eligible: eligibleCount,
      selected_zh: selectedCount,
      inaccessible_selected: inaccessibleSelected,
      auth_required_selected: authRequiredSelected,
    },
    data: { catalog, sources, evidence },
  };
}

async function main() {
  const args = process.argv.slice(2);
  let threadFilter = null;
  let checkAll = false;
  let requireAll = false;
  let strictHttp = false;
  const targetIds = [];

  for (let i = 0; i < args.length; i++) {
    const arg = args[i];
    if (arg === '--all') checkAll = true;
    else if (arg === '--require-all') { checkAll = true; requireAll = true; }
    else if (arg === '--strict-http') strictHttp = true;
    else if (arg === '--thread') threadFilter = args[++i]?.toUpperCase();
    else if (arg.startsWith('--thread=')) threadFilter = arg.split('=')[1]?.toUpperCase();
    else if (arg === '--help' || arg === '-h') {
      console.log('Usage: node scripts/verify-os-shard.mjs [<os-id> ...] [--thread T1] [--all] [--require-all] [--strict-http]');
      process.exit(0);
    } else {
      targetIds.push(arg);
    }
  }

  const websiteRoot = process.cwd();
  const manifest = await loadManifest(websiteRoot);
  const manifestErrors = await verifyManifestSyncWithCore(websiteRoot, manifest);
  if (manifestErrors.length) {
    console.error('Manifest 同步校验失败:');
    manifestErrors.forEach(e => console.error(`  - ${e}`));
    process.exit(1);
  }

  let selectedDefs = manifest.shards;
  if (threadFilter) {
    selectedDefs = manifest.shards.filter(s => s.thread === threadFilter);
    if (!selectedDefs.length) {
      console.error(`未知线程编号: ${threadFilter}（有效值 T1-T8）`);
      process.exit(1);
    }
  } else if (targetIds.length) {
    const byId = new Map(manifest.shards.map(s => [s.id, s]));
    selectedDefs = targetIds.map(id => {
      const found = byId.get(id);
      if (!found) {
        console.error(`manifest.json 中不存在 shard: ${id}`);
        process.exit(1);
      }
      return found;
    });
  } else if (!checkAll) {
    checkAll = true;
  }

  const baselineCodenames = await loadBaselineCodenames(websiteRoot);
  const globalCodenames = new Map();
  let failedCount = 0;
  let passedCount = 0;
  let missingCount = 0;
  let warningCount = 0;

  for (const def of selectedDefs) {
    const result = await verifySingleShard(websiteRoot, def, baselineCodenames, { strictHttp });
    if (result.status === 'missing') {
      missingCount++;
      const mustExist = requireAll || targetIds.length > 0 || Boolean(threadFilter);
      if (mustExist) {
        failedCount++;
        console.error(`[FAIL] ${def.id} (${def.thread}): 尚未创建分片文件 src/data/os-shards/${def.id}/{catalog,sources,evidence}.json`);
      } else {
        console.log(`[PENDING] ${def.id} (${def.thread})`);
      }
      continue;
    }

    for (const code of result.codenames) {
      if (globalCodenames.has(code)) {
        result.errors.push(`跨分片 codename 冲突: "${code}" 同时出现在 ${globalCodenames.get(code)} 与 ${def.id}`);
        result.status = 'failed';
      } else {
        globalCodenames.set(code, def.id);
      }
    }

    warningCount += result.warnings.length;
    if (result.status === 'passed') {
      passedCount++;
      const s = result.stats;
      console.log(`[PASS] ${def.id} (${def.thread}): ${s.versions} 版本, ${s.panels} 面板, ${s.candidates} 候选 (${s.selected_zh} 展示)${result.warnings.length ? `, ${result.warnings.length} 警告` : ''}`);
    } else {
      failedCount++;
      console.error(`[FAIL] ${def.id} (${def.thread}): ${result.errors.length} 错误, ${result.warnings.length} 警告`);
      result.errors.forEach(e => console.error(`  ✗ ${e}`));
    }
    result.warnings.forEach(w => console.warn(`  ! ${w}`));
  }

  console.log(`\n汇总: manifest 与 Core OsImages (${manifest.baseline.length} 基线 + ${manifest.skipped.length} 跳过 + ${manifest.shards.length} 分片 = 29) 一致 | 通过 ${passedCount} | 待采集 ${missingCount} | 失败 ${failedCount} | 警告 ${warningCount}`);
  if (failedCount > 0) process.exit(1);
}

if (process.argv[1] && import.meta.url === pathToFileURL(path.resolve(process.argv[1])).href) {
  await main();
}
