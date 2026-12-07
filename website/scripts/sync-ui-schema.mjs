import { createHash } from 'node:crypto';
import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
export const WEBSITE_ROOT = path.resolve(__dirname, '..');
export const REPO_ROOT = path.resolve(WEBSITE_ROOT, '..');
export const SOURCE_UI_SCHEMA_PATH = path.join(REPO_ROOT, 'src', 'ExHyperV.Core', 'Contracts', 'UiSchema.json');
export const WOW_UI_SCHEMA_PATH = path.join(REPO_ROOT, 'src', 'ExHyperV.WoW', 'scripts', 'ui-schema.json');

const FORBIDDEN_PUNCT_RE = /[\u003b\uff1b\u00b7]/;

function hasUtf8Bom(buf) {
  return buf.length >= 3 && buf[0] === 0xef && buf[1] === 0xbb && buf[2] === 0xbf;
}

function stripXmlEntities(text) {
  return String(text ?? '').replace(/&(?:#x[0-9a-fA-F]+|#\d+|[a-zA-Z]+);/g, '');
}

function isAllowedPunctuationException(text) {
  if (/\*\.[a-z0-9]+\u003b/i.test(text)) return true;
  if (/\u003bq=0\.\d/i.test(text)) return true;
  return false;
}

function collectForbiddenPunctuation(value, jsonPath, hits) {
  if (typeof value === 'string') {
    const scrubbed = stripXmlEntities(value);
    if (!isAllowedPunctuationException(scrubbed) && FORBIDDEN_PUNCT_RE.test(scrubbed)) {
      hits.push(`Forbidden punctuation at ${jsonPath}: ${JSON.stringify(value)}`);
    }
    return;
  }
  if (Array.isArray(value)) {
    for (let i = 0; i < value.length; i += 1) {
      collectForbiddenPunctuation(value[i], `${jsonPath}[${i}]`, hits);
    }
    return;
  }
  if (value && typeof value === 'object') {
    for (const [k, v] of Object.entries(value)) {
      collectForbiddenPunctuation(v, `${jsonPath}.${k}`, hits);
    }
  }
}

export function runUiSchemaSync({
  write = false,
  sourcePath = SOURCE_UI_SCHEMA_PATH,
  targetPath = WOW_UI_SCHEMA_PATH
} = {}) {
  const errors = [];

  if (!existsSync(sourcePath)) {
    errors.push(`Missing source UiSchema contract: ${sourcePath}`);
    return {
      ok: false,
      wroteFile: false,
      outOfSync: true,
      sha256: '',
      bytes: 0,
      schemaVersion: null,
      sectionCount: 0,
      schemaSectionCount: 0,
      bespokeCanvasCount: 0,
      errors
    };
  }

  const sourceBuf = readFileSync(sourcePath);
  const sha256 = createHash('sha256').update(sourceBuf).digest('hex');

  if (hasUtf8Bom(sourceBuf)) {
    errors.push('Source UiSchema.json must be UTF-8 without BOM');
  }
  if (sourceBuf.includes(0x0d)) {
    errors.push('Source UiSchema.json must use LF line endings');
  }

  let parsed = null;
  try {
    parsed = JSON.parse(sourceBuf.toString('utf8'));
  } catch (err) {
    errors.push(`Source UiSchema.json is not valid JSON: ${err?.message || String(err)}`);
  }

  if (parsed !== null) {
    if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
      errors.push('Source UiSchema.json root value must be an object');
    } else {
      if (parsed.schemaVersion !== 1) {
        errors.push(`Source UiSchema.json schemaVersion must be 1, got ${JSON.stringify(parsed.schemaVersion)}`);
      }
      if (!Array.isArray(parsed.sections)) {
        errors.push('Source UiSchema.json must contain a sections array');
      }
      collectForbiddenPunctuation(parsed, '$', errors);
    }
  }

  const targetExists = existsSync(targetPath);
  const targetBuf = targetExists ? readFileSync(targetPath) : null;
  const outOfSync = !targetBuf || !sourceBuf.equals(targetBuf);

  let wroteFile = false;
  if (write && errors.length === 0 && outOfSync) {
    mkdirSync(path.dirname(targetPath), { recursive: true });
    writeFileSync(targetPath, sourceBuf);
    wroteFile = true;
  }

  const sections = Array.isArray(parsed?.sections) ? parsed.sections : [];
  const schemaSectionCount = sections.filter((s) => s?.renderMode === 'schema').length;
  const bespokeCanvasCount = Array.isArray(parsed?.bespokeCanvases) ? parsed.bespokeCanvases.length : 0;
  const remainingOutOfSync = write && errors.length === 0 ? false : outOfSync;
  const ok = errors.length === 0 && !remainingOutOfSync;

  return {
    ok,
    wroteFile,
    outOfSync: remainingOutOfSync,
    sha256,
    bytes: sourceBuf.length,
    schemaVersion: parsed?.schemaVersion ?? null,
    sectionCount: sections.length,
    schemaSectionCount,
    bespokeCanvasCount,
    errors
  };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const hasWrite = process.argv.includes('--write');
  const hasCheck = process.argv.includes('--check');
  if (hasWrite && hasCheck) {
    console.error('[sync-ui-schema] FAIL: Pass either --write or --check, not both.');
    process.exit(1);
  }
  const write = hasWrite;
  const res = runUiSchemaSync({ write });

  if (res.wroteFile) {
    console.log(
      `[sync-ui-schema] Updated src/ExHyperV.WoW/scripts/ui-schema.json (${res.bytes} bytes, sha256=${res.sha256}).`
    );
  }

  if (res.ok) {
    console.log(
      `[sync-ui-schema] OK (v${res.schemaVersion}, sections=${res.sectionCount}, schema=${res.schemaSectionCount}, canvases=${res.bespokeCanvasCount}, bytes=${res.bytes}, sha256=${res.sha256.slice(0, 12)})`
    );
  } else {
    for (const err of res.errors) {
      console.error(`[sync-ui-schema] FAIL: ${err}`);
    }
    if (res.outOfSync) {
      console.error(
        '[sync-ui-schema] FAIL: src/ExHyperV.WoW/scripts/ui-schema.json is out of sync. Run `node website/scripts/sync-ui-schema.mjs --write`.'
      );
    }
    process.exitCode = 1;
  }
}
