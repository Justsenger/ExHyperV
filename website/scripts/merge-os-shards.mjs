import { readFile, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { isEligibleSource, selectImageSources } from '../src/data/image-source-selection.js';
import {
  loadManifest,
  verifyManifestSyncWithCore,
  loadBaselineCodenames,
  verifySingleShard,
} from './verify-os-shard.mjs';

const args = process.argv.slice(2);
const apply = args.includes('--apply');
const requireAll = args.includes('--require-all');
const onlyArg = args.find(a => a.startsWith('--only='))?.slice('--only='.length)
  || (args.includes('--only') ? args[args.indexOf('--only') + 1] : null);
const onlySet = onlyArg ? new Set(onlyArg.split(',').map(s => s.trim()).filter(Boolean)) : null;

if (args.includes('--help') || args.includes('-h')) {
  console.log('Usage: node scripts/merge-os-shards.mjs [--apply] [--require-all] [--only debian,alpine]');
  console.log('Default mode is dry-run (no files modified). Pass --apply to write merged data files.');
  process.exit(0);
}

const websiteRoot = process.cwd();
const manifest = await loadManifest(websiteRoot);
const manifestErrors = await verifyManifestSyncWithCore(websiteRoot, manifest);
if (manifestErrors.length) {
  console.error('Manifest 同步校验失败:');
  manifestErrors.forEach(e => console.error(`  - ${e}`));
  process.exit(1);
}

const catalogPath = path.join(websiteRoot, 'src/data/catalog.json');
const previewsPath = path.join(websiteRoot, 'src/data/system-previews.json');
const sourcesPath = path.join(websiteRoot, 'src/data/image-sources.json');

const existingCatalog = JSON.parse(await readFile(catalogPath, 'utf8'));
const existingPreviews = JSON.parse(await readFile(previewsPath, 'utf8'));
const existingSources = JSON.parse(await readFile(sourcesPath, 'utf8'));

// Preserve existing Windows & Ubuntu baselines verbatim.
const baselineNames = new Set(manifest.baseline.map(b => b.display_name));
const baselineCategories = existingCatalog.categories.filter(cat => baselineNames.has(cat.name));
const baselineIds = new Set();
for (const cat of baselineCategories) {
  for (const g of cat.groups) {
    for (const d of g.devices) baselineIds.add(d.codename);
  }
}

const baselineCodenamesWithAliases = await loadBaselineCodenames(websiteRoot);
const verifiedShards = [];
const missingShards = [];
const failedShards = [];
const crossShardCodes = new Map();

for (const def of manifest.shards) {
  if (onlySet && !onlySet.has(def.id)) continue;
  const result = await verifySingleShard(websiteRoot, def, baselineCodenamesWithAliases);
  if (result.status === 'missing') {
    missingShards.push(def.id);
    continue;
  }
  for (const code of result.codenames) {
    if (crossShardCodes.has(code)) {
      result.errors.push(`跨分片 codename 冲突: "${code}" 同时存在于 ${crossShardCodes.get(code)} 与 ${def.id}`);
      result.status = 'failed';
    } else {
      crossShardCodes.set(code, def.id);
    }
  }
  if (result.status === 'failed') {
    failedShards.push(result);
  } else {
    verifiedShards.push({ def, result });
  }
}

if (failedShards.length) {
  console.error(`发现 ${failedShards.length} 个校验失败的分片，已中止合并:`);
  for (const f of failedShards) {
    console.error(`  - ${f.id}: ${f.errors.length} 错误`);
    f.errors.slice(0, 10).forEach(e => console.error(`      ✗ ${e}`));
  }
  process.exit(1);
}

if (requireAll && missingShards.length) {
  console.error(`--require-all 模式下仍有 ${missingShards.length} 个未完成分片: ${missingShards.join(', ')}`);
  process.exit(1);
}

const mergedCategories = [...baselineCategories];
const mergedCounts = {};
for (const cat of baselineCategories) {
  mergedCounts[cat.name] = Object.fromEntries(cat.groups.map(g => [g.name, g.devices.length]));
}

const mergedPreviews = {};
const mergedRecords = {};
for (const id of baselineIds) {
  if (existingPreviews[id]) mergedPreviews[id] = existingPreviews[id];
  if (existingSources.records[id]) mergedRecords[id] = existingSources.records[id];
}

let addedVersions = 0;
let addedPanels = 0;
let addedCandidates = 0;

for (const { def, result } of verifiedShards) {
  const { catalog: shardCatalog, sources: shardSources } = result.data;
  const cat = {
    os_type: def.os_type,
    ...structuredClone(shardCatalog.category),
  };
  mergedCategories.push(cat);
  mergedCounts[cat.name] = Object.fromEntries(cat.groups.map(g => [g.name, g.devices.length]));

  for (const group of cat.groups) {
    for (const device of group.devices) {
      addedVersions++;
      const prevExisting = existingPreviews[device.codename] || {};
      const previewEntry = {};
      for (const arch of device.architectures) {
        addedPanels++;
        const keep = prevExisting[arch] || {};
        previewEntry[arch] = {
          image: keep.image ?? null,
          ...(keep.image_width !== undefined ? { image_width: keep.image_width } : {}),
          ...(keep.image_height !== undefined ? { image_height: keep.image_height } : {}),
          build_number: device.build_number ?? null,
          wddm: null,
          description: '',
        };
      }
      mergedPreviews[device.codename] = previewEntry;

      const srcEntry = structuredClone(shardSources.records[device.codename]);
      mergedRecords[device.codename] = srcEntry;
      for (const arch of device.architectures) {
        addedCandidates += srcEntry[arch].length;
      }
    }
  }
}

const totalVersions = mergedCategories.reduce(
  (sum, cat) => sum + cat.groups.reduce((gSum, g) => gSum + g.devices.length, 0),
  0,
);
const aliasTotal = (existingCatalog.architecture_aliases?.length || 0) + (existingCatalog.version_aliases?.length || 0);

// Recompute accurate image-sources summary counts.
const verificationStatusCounts = {};
const kindCounts = {};
const uniqueUrls = new Set();
let architecturePanels = 0;
let candidateReferences = 0;
let eligibleCandidateReferences = 0;
let minimumCandidatesPerPanel = Infinity;
let panelsWithExact = 0;
const panelsOnlyCollectionOrSearch = [];
let totalVariantCount = 0;
let thirdPartyMirrorVariantCount = 0;

const exactMatchSet = new Set([
  'exact_version_arch',
  'exact_version_arch_for_selected_files',
  'current_release_arch',
  'exact_version',
  'exact_service_pack_update',
  'version_matches_originality_unverified',
]);

for (const [versionId, archMap] of Object.entries(mergedRecords)) {
  for (const [arch, candidates] of Object.entries(archMap)) {
    architecturePanels++;
    minimumCandidatesPerPanel = Math.min(minimumCandidatesPerPanel, candidates.length);
    for (const s of candidates) {
      candidateReferences++;
      if (isEligibleSource(s)) eligibleCandidateReferences++;
      if (s.url) uniqueUrls.add(s.url);
      const st = s.verification?.status || 'not_checked';
      verificationStatusCounts[st] = (verificationStatusCounts[st] || 0) + 1;
      const kd = s.kind || 'unclassified';
      kindCounts[kd] = (kindCounts[kd] || 0) + 1;
      if (Array.isArray(s.variants)) {
        totalVariantCount += s.variants.length;
        if (s.origin_provider === 'bobpony' || s.origin_provider === 'massgrave') {
          thirdPartyMirrorVariantCount += s.variants.length;
        }
      }
    }
    const selected = selectImageSources(candidates, { language: 'zh-CN' });
    if (selected.some(s => exactMatchSet.has(s.match))) {
      panelsWithExact++;
    } else {
      panelsOnlyCollectionOrSearch.push({ version_id: versionId, architecture: arch });
    }
  }
}

const today = new Date().toISOString().slice(0, 10);
const nextCatalog = {
  ...existingCatalog,
  checked_on: verifiedShards.length ? today : existingCatalog.checked_on,
  counts: mergedCounts,
  total: totalVersions,
  route_total: totalVersions + aliasTotal,
  categories: mergedCategories,
  shard_merge: {
    merged_on: today,
    included_shards: verifiedShards.map(x => x.def.id),
    pending_shards: missingShards,
    skipped_os_types: manifest.skipped.map(x => x.os_type),
  },
};

const nextSources = {
  ...existingSources,
  checked_on: verifiedShards.length ? today : existingSources.checked_on,
  summary: {
    ...existingSources.summary,
    record_count: Object.keys(mergedRecords).length,
    architecture_panels: architecturePanels,
    candidate_references: candidateReferences,
    eligible_candidate_references: eligibleCandidateReferences,
    unique_urls: uniqueUrls.size,
    minimum_candidates_per_panel: Number.isFinite(minimumCandidatesPerPanel) ? minimumCandidatesPerPanel : 0,
    verification_status_counts: verificationStatusCounts,
    kind_counts: kindCounts,
    panels_with_exact_version_candidates: panelsWithExact,
    panels_with_only_collection_or_search_candidates: panelsOnlyCollectionOrSearch,
    language_variant_count: thirdPartyMirrorVariantCount,
    total_variant_count: totalVariantCount,
  },
  records: mergedRecords,
};

console.log(`模式: ${apply ? 'APPLY（写入主数据文件）' : 'DRY-RUN（预览，未写入）'}`);
console.log(`基线保留: Windows + Ubuntu (${baselineIds.size} 版本)`);
console.log(`已就绪分片 (${verifiedShards.length}/${onlySet ? onlySet.size : manifest.shards.length}): ${verifiedShards.length ? verifiedShards.map(x => x.def.id).join(', ') : '无'}`);
console.log(`待采集分片 (${missingShards.length}): ${missingShards.length ? missingShards.join(', ') : '无'}`);
console.log(`预计合并结果: ${totalVersions} 版本 (+${addedVersions}), ${architecturePanels} 面板 (+${addedPanels}), ${candidateReferences} 候选 (+${addedCandidates}), ${eligibleCandidateReferences} 有效候选, ${totalVariantCount} 变体`);

if (apply) {
  if (verifiedShards.length === 0) {
    console.log('当前没有可合入的新分片，跳过写入以避免无意义改动。');
    process.exit(0);
  }
  await Promise.all([
    writeFile(catalogPath, `${JSON.stringify(nextCatalog, null, 2)}\n`, 'utf8'),
    writeFile(previewsPath, `${JSON.stringify(mergedPreviews, null, 2)}\n`, 'utf8'),
    writeFile(sourcesPath, `${JSON.stringify(nextSources, null, 2)}\n`, 'utf8'),
  ]);
  console.log('已写入 src/data/{catalog,system-previews,image-sources}.json。');
  console.log('提示: 合并新系统后请同步完成官网适配（图标/厂商映射/测试硬编码）再运行 pnpm build && pnpm verify。');
}
