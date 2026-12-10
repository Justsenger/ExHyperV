import { cpSync, existsSync, lstatSync, mkdirSync, readlinkSync, rmSync, symlinkSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { auditDesignTokens } from './sync-design-tokens.mjs';
import { runI18nSync } from './sync-i18n.mjs';
import { runUiSchemaSync } from './sync-ui-schema.mjs';
import { syncWowData } from './sync-wow-data.mjs';

const WEBSITE_ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SOURCE_DIR = path.resolve(WEBSITE_ROOT, '..', 'src', 'ExHyperV.WoW', 'public', 'ui-design');
const TARGET_DIR = path.join(WEBSITE_ROOT, 'public', 'ui-design');

function linkOrCopyDir(sourceDir, targetDir, preferCopy = false) {
  if (!existsSync(sourceDir)) {
    throw new Error(`Missing ExHyperV.WoW asset directory: ${sourceDir}`);
  }
  mkdirSync(path.dirname(targetDir), { recursive: true });

  const existingStat = lstatSync(targetDir, { throwIfNoEntry: false });
  if (existingStat) {
    if (!preferCopy && existingStat.isSymbolicLink()) {
      const currentTarget = path.resolve(path.dirname(targetDir), readlinkSync(targetDir));
      if (currentTarget === path.resolve(sourceDir)) return;
    }
    rmSync(targetDir, { recursive: true, force: true });
  }

  if (!preferCopy) {
    try {
      const linkType = process.platform === 'win32' ? 'junction' : 'dir';
      symlinkSync(sourceDir, targetDir, linkType);
      return;
    } catch {
      // Fall back to copying when symlinks/junctions are disallowed.
    }
  }
  cpSync(sourceDir, targetDir, { recursive: true, force: true });
}

const checkOnly = process.argv.includes('--check');
if (checkOnly) {
  if (!existsSync(SOURCE_DIR)) {
    throw new Error(`Missing ExHyperV.WoW asset directory: ${SOURCE_DIR}`);
  }
} else {
  const preferCopy = Boolean(process.env.CI);
  linkOrCopyDir(SOURCE_DIR, TARGET_DIR, preferCopy);
}

const staleWowData = syncWowData();
if (staleWowData.length) {
  console.error('[sync-wow-data] Run node website/scripts/sync-wow-data.mjs --write to update ' + staleWowData.join(', '));
  process.exit(1);
}

const tokenAudit = auditDesignTokens();
if (tokenAudit.diffs.length > 0) {
  console.error(`[sync-design-tokens] FAIL: ${tokenAudit.diffs.length} token difference(s) detected:`);
  for (const d of tokenAudit.diffs) {
    console.error(`  - [${d.source}] ${d.message}`);
  }
  process.exit(1);
}
console.log(
  `[sync-design-tokens] OK (shared=${tokenAudit.summary.sharedDark}/${tokenAudit.summary.sharedLight}, xamlOnly=${tokenAudit.summary.xamlOnlyDark}/${tokenAudit.summary.xamlOnlyLight}, glyphs=${tokenAudit.summary.glyphs})`
);

const i18nAudit = runI18nSync({ write: false });
if (!i18nAudit.ok) {
  if (i18nAudit.missing.length > 0) {
    console.error(`[sync-i18n] FAIL: ${i18nAudit.missing.length} missing static CJK key(s). Run \`node website/scripts/sync-i18n.mjs --write\`.`);
    for (const item of i18nAudit.missing.slice(0, 10)) {
      console.error(`  - ${JSON.stringify(item.key)} (${item.files.join(', ')})`);
    }
  }
  for (const err of i18nAudit.errors) {
    console.error(`  - ${err}`);
  }
  if (i18nAudit.outOfSync) {
    console.error('[sync-i18n] FAIL: i18n-en.js is out of sync. Run `node website/scripts/sync-i18n.mjs --write`.');
  }
  process.exit(1);
}
console.log(
  `[sync-i18n] OK (scanned=${i18nAudit.totalScannedKeys}, resx=${i18nAudit.matchedFromResx}, overrides=${i18nAudit.matchedFromOverrides}, missing=0)`
);

const uiSchemaAudit = runUiSchemaSync({ write: false });
if (!uiSchemaAudit.ok) {
  for (const err of uiSchemaAudit.errors) {
    console.error(`[sync-ui-schema] FAIL: ${err}`);
  }
  if (uiSchemaAudit.outOfSync) {
    console.error(
      '[sync-ui-schema] FAIL: src/ExHyperV.WoW/scripts/ui-schema.json is out of sync. Run `node website/scripts/sync-ui-schema.mjs --write`.'
    );
  }
  process.exit(1);
}
console.log(
  `[sync-ui-schema] OK (v${uiSchemaAudit.schemaVersion}, sections=${uiSchemaAudit.sectionCount}, schema=${uiSchemaAudit.schemaSectionCount}, canvases=${uiSchemaAudit.bespokeCanvasCount}, sha256=${uiSchemaAudit.sha256.slice(0, 12)})`
);

console.log(`[sync-exhyperv-wow] Ready: ${SOURCE_DIR}`);
