import assert from 'node:assert/strict';
import { parse } from '@babel/parser';
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';
import { fileURLToPath, pathToFileURL } from 'node:url';
import { runI18nSync } from './sync-i18n.mjs';
import { runUiSchemaSync } from './sync-ui-schema.mjs';
import { syncWowData } from './sync-wow-data.mjs';
import { CORE_EN_DICT, WOW_CORE_METADATA } from '../../src/ExHyperV.WoW/scripts/i18n-core.g.js';
import { EN_DICT, WOW_ONLY_EN_DICT } from '../../src/ExHyperV.WoW/scripts/i18n-en.js';
import '../../src/ExHyperV.WoW/tests/core-contract.test.mjs';
import '../../src/ExHyperV.WoW/tests/server-contract.test.mjs';

const websiteRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const repoRoot = path.resolve(websiteRoot, '..');
const wowRoot = path.join(repoRoot, 'src', 'ExHyperV.WoW');
const wowScriptsRoot = path.join(wowRoot, 'scripts');
const vectorsPath = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'TestVectors', 'dual-ui-vectors.json');

const vectors = JSON.parse(fs.readFileSync(vectorsPath, 'utf8'));

const vmStateMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'vm-state.js')).href);
const vmCondMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'vm-conditions.js')).href);
const noticeMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'notice-modal.js')).href);
const storageHelpersMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'devices', 'storage-helpers.js')).href);
const { handleConsolePowerMessage } = await import(pathToFileURL(path.join(wowScriptsRoot, 'ui-design-app.js')).href);

test('a stale console tab cannot send a power command to the selected VM', async () => {
  const vmA = { id: 'vm-a', running: true };
  const vmB = { id: 'vm-b', running: true };
  const activeVms = [vmA, vmB];
  let selectedVm = vmA;
  const replies = [];
  const powerCalls = [];
  const context = {
    activeVms,
    appCtx: {
      getVm: () => selectedVm,
      emitHostAppEvent: (channel, payload) => replies.push({ channel, payload })
    },
    serverAdapter: { isLive: true },
    executePowerCommand: async (vm, action) => {
      powerCalls.push({ id: vm.id, action });
      vm.running = false;
    }
  };
  const message = {
    from: 'host',
    channel: 'exhyperv:console-power',
    payload: { id: vmA.id, action: 'stop', running: false, cid: 'console-a', requestId: 'power-1' }
  };

  activeVms.shift();
  selectedVm = vmB;
  await handleConsolePowerMessage(message, context);

  assert.deepEqual(powerCalls, []);
  assert.equal(vmB.running, true);
  assert.deepEqual(replies, [{
    channel: 'exhyperv:console-power-reply',
    payload: {
      cid: 'console-a', requestId: 'power-1', ok: false, errorKind: 'NotFound', error: '找不到目标虚拟机'
    }
  }]);
  assert.match(EN_DICT['找不到目标虚拟机'], /^[^;；·]+$/);

  await handleConsolePowerMessage({ ...message, payload: { ...message.payload, id: '' } }, context);
  assert.equal(replies.at(-1).payload.errorKind, 'NotFound');
  assert.deepEqual(powerCalls, []);

  await handleConsolePowerMessage({
    ...message, payload: { ...message.payload, id: vmB.id, cid: 'console-b', requestId: 'power-2' }
  }, context);
  assert.deepEqual(powerCalls, [{ id: vmB.id, action: 'stop' }]);
  assert.deepEqual(replies.at(-1), {
    channel: 'exhyperv:console-power-reply',
    payload: { cid: 'console-b', requestId: 'power-2', ok: true, running: false }
  });
});

function walkFiles(dir, predicate = () => true, out = []) {
  if (!fs.existsSync(dir)) return out;
  for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
    const full = path.join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name === 'node_modules') continue;
      walkFiles(full, predicate, out);
    } else if (predicate(full)) {
      out.push(full);
    }
  }
  return out;
}

function readWowDomainSource(entry, domain) {
  const files = [
    path.join(wowScriptsRoot, entry),
    ...walkFiles(path.join(wowScriptsRoot, domain), (file) => file.endsWith('.js'))
  ];
  return files.map((file) => fs.readFileSync(file, 'utf8')).join('\n');
}

/**
 * Strips single-line (//) and block comments while keeping string/template literals and
 * newline offsets intact so reported line numbers match the original file.
 */
function stripJsComments(source) {
  let out = '';
  let i = 0;
  const n = source.length;
  let state = 'code';
  while (i < n) {
    const ch = source[i];
    const next = i + 1 < n ? source[i + 1] : '';
    if (state === 'code') {
      if (ch === '/' && next === '/') {
        state = 'line-comment';
        out += '  ';
        i += 2;
      } else if (ch === '/' && next === '*') {
        state = 'block-comment';
        out += '  ';
        i += 2;
      } else if (ch === "'") {
        state = 'sq';
        out += ch;
        i += 1;
      } else if (ch === '"') {
        state = 'dq';
        out += ch;
        i += 1;
      } else if (ch === '`') {
        state = 'tpl';
        out += ch;
        i += 1;
      } else {
        out += ch;
        i += 1;
      }
    } else if (state === 'line-comment') {
      if (ch === '\n') {
        state = 'code';
        out += '\n';
      } else {
        out += ' ';
      }
      i += 1;
    } else if (state === 'block-comment') {
      if (ch === '*' && next === '/') {
        state = 'code';
        out += '  ';
        i += 2;
      } else {
        out += ch === '\n' ? '\n' : ' ';
        i += 1;
      }
    } else if (state === 'sq' || state === 'dq') {
      const quote = state === 'sq' ? "'" : '"';
      if (ch === '\\' && i + 1 < n) {
        out += ch + next;
        i += 2;
      } else if (ch === quote || ch === '\n') {
        state = 'code';
        out += ch;
        i += 1;
      } else {
        out += ch;
        i += 1;
      }
    } else if (state === 'tpl') {
      if (ch === '\\' && i + 1 < n) {
        out += ch + next;
        i += 2;
      } else if (ch === '`') {
        state = 'code';
        out += ch;
        i += 1;
      } else {
        out += ch;
        i += 1;
      }
    }
  }
  return out;
}

function stripXmlEntities(text) {
  return String(text ?? '').replace(/&(?:#x[0-9a-fA-F]+|#\d+|[a-zA-Z]+);/g, '');
}

function isAllowedPunctuationException(text) {
  if (/\*\.[a-z0-9]+;/i.test(text)) return true; // File picker filter expression
  if (/;q=0\.\d/i.test(text)) return true; // RFC Accept-Language weight
  return false;
}

const FORBIDDEN_UI_PUNCT_RE = /[\u003b\uff1b\u00b7]/;

// ============================================================================
// G2: Static Architecture & Copy Gates
// ============================================================================

test('G2-1: zero bare vm.running / vm?.running reads in WoW settings and device views', () => {
  const appSettingsFiles = walkFiles(
    path.join(wowScriptsRoot, 'app'),
    (f) => /^vm-settings-.*\.js$/i.test(path.basename(f))
  );
  const deviceFiles = walkFiles(
    path.join(wowScriptsRoot, 'devices'),
    (file) => /^(?:network|pcie|serial|storage|vtpm)(?:-[\w-]+)?\.js$/i.test(path.basename(file))
  );
  const targets = [
    ...appSettingsFiles,
    path.join(wowScriptsRoot, 'ui-design-compute.js'),
    ...deviceFiles
  ];

  const bareReadRe = /(?<!\w)vm\??\.running\b(?!\s*=[^=])/g;
  const hits = [];
  for (const file of targets) {
    assert.ok(fs.existsSync(file), `Expected G2 target file to exist: ${file}`);
    const stripped = stripJsComments(fs.readFileSync(file, 'utf8'));
    const lines = stripped.split(/\r?\n/);
    lines.forEach((line, idx) => {
      bareReadRe.lastIndex = 0;
      if (bareReadRe.test(line)) {
        hits.push(`${path.relative(repoRoot, file)}:${idx + 1}: ${line.trim()}`);
      }
    });
  }
  assert.deepEqual(hits, [], `Found forbidden bare vm.running reads:\n${hits.join('\n')}`);
});

test('G2-2: zero dead mmioCondition property reads/writes under ExHyperV.WoW/scripts', () => {
  const jsFiles = walkFiles(wowScriptsRoot, (f) => f.endsWith('.js'));
  const hits = [];
  for (const file of jsFiles) {
    const stripped = stripJsComments(fs.readFileSync(file, 'utf8'));
    const lines = stripped.split(/\r?\n/);
    lines.forEach((line, idx) => {
      if (/\bmmioCondition(?:ByVm)?\b/.test(line)) {
        hits.push(`${path.relative(repoRoot, file)}:${idx + 1}: ${line.trim()}`);
      }
    });
  }
  assert.deepEqual(hits, [], `Found dead mmioCondition references:\n${hits.join('\n')}`);
});

test('G2-3: zero forbidden punctuation (;, fullwidth semicolon, middle dot) in localization and design docs', () => {
  const hits = [];

  // 1. .NET .resx files
  const resxDirs = [
    path.join(repoRoot, 'src', 'ExHyperV.App', 'Localization'),
    path.join(repoRoot, 'src', 'ExHyperV.Core', 'Properties'),
    path.join(repoRoot, 'src', 'ExHyperV.Server', 'Localization'),
    path.join(repoRoot, 'src', 'ExHyperV.Mcp', 'Localization')
  ];
  const resxEntryRe = /<data\s+[^>]*name="([^"]+)"[^>]*>[\s\S]*?<value>([\s\S]*?)<\/value>/g;
  for (const dir of resxDirs) {
    for (const file of walkFiles(dir, (f) => f.endsWith('.resx'))) {
      const content = fs.readFileSync(file, 'utf8');
      resxEntryRe.lastIndex = 0;
      let match;
      while ((match = resxEntryRe.exec(content)) !== null) {
        const [, keyName, rawVal] = match;
        const scrubbed = stripXmlEntities(rawVal);
        if (isAllowedPunctuationException(scrubbed)) continue;
        if (FORBIDDEN_UI_PUNCT_RE.test(scrubbed)) {
          hits.push(`${path.relative(repoRoot, file)} [${keyName}]: ${rawVal}`);
        }
      }
    }
  }

  // 2. ExHyperV.WoW/scripts/i18n*.js string values
  const dictionaries = [['i18n-core.g.js', CORE_EN_DICT], ['i18n-en.js', WOW_ONLY_EN_DICT]];
  for (const [filename, dictionary] of dictionaries) {
    for (const [zhKey, enVal] of Object.entries(dictionary)) {
      if (FORBIDDEN_UI_PUNCT_RE.test(zhKey) || FORBIDDEN_UI_PUNCT_RE.test(enVal)) {
        hits.push(`${filename} [${JSON.stringify(zhKey)}] => ${JSON.stringify(enVal)}`);
      }
    }
  }
  const i18nFiles = walkFiles(
    wowScriptsRoot,
    (f) => /^i18n.*\.js$/i.test(path.basename(f)) && !dictionaries.some(([filename]) => path.basename(f) === filename)
  );
  const stringLitRe = /(['"])((?:\\.|(?!\1)[^\\\r\n])*)\1/g;
  for (const file of i18nFiles) {
    const stripped = stripJsComments(fs.readFileSync(file, 'utf8'));
    const lines = stripped.split(/\r?\n/);
    lines.forEach((line, idx) => {
      stringLitRe.lastIndex = 0;
      let m;
      while ((m = stringLitRe.exec(line)) !== null) {
        const val = stripXmlEntities(m[2]);
        if (isAllowedPunctuationException(val)) continue;
        if (FORBIDDEN_UI_PUNCT_RE.test(val)) {
          hits.push(`${path.relative(repoRoot, file)}:${idx + 1}: ${m[0]}`);
        }
      }
    });
  }

  // 3. Companion design docs ../Dev/ExHyperV/design/*.md (when sibling repo exists)
  const devDesignDir = path.resolve(repoRoot, '..', 'Dev', 'ExHyperV', 'design');
  if (fs.existsSync(devDesignDir)) {
    for (const file of walkFiles(devDesignDir, (f) => f.endsWith('.md'))) {
      const lines = fs.readFileSync(file, 'utf8').split(/\r?\n/);
      let inFence = false;
      lines.forEach((line, idx) => {
        if (/^\s*```/.test(line)) {
          inFence = !inFence;
          return;
        }
        if (inFence) return;
        const scrubbed = stripXmlEntities(line.replace(/`[^`]*`/g, ''));
        if (isAllowedPunctuationException(scrubbed)) return;
        if (FORBIDDEN_UI_PUNCT_RE.test(scrubbed)) {
          hits.push(`${path.relative(repoRoot, file)}:${idx + 1}: ${line.trim()}`);
        }
      });
    }
  }

  assert.deepEqual(hits, [], `Found forbidden UI punctuation:\n${hits.join('\n')}`);
});

test('G2-4: WinUI 3 views contain zero hardcoded SetSwitch(..., true, ...) or raw InvalidOperationException(*.Error)', () => {
  const appUiDir = path.join(repoRoot, 'src', 'ExHyperV.App', 'UI');
  const csFiles = walkFiles(appUiDir, (f) => f.endsWith('.cs'));
  assert.ok(csFiles.length > 0, 'Expected WinUI 3 .cs files under src/ExHyperV.App/UI');

  const hits = [];
  for (const file of csFiles) {
    const raw = fs.readFileSync(file, 'utf8');
    const stripped = stripJsComments(raw);
    const lines = stripped.split(/\r?\n/);
    lines.forEach((line, idx) => {
      if (/\bSetSwitch\s*\([^)]*,\s*true\s*,/.test(line)) {
        hits.push(`SetSwitch hardcoded true: ${path.relative(repoRoot, file)}:${idx + 1}: ${line.trim()}`);
      }
    });

    const invRe = /\bnew\s+InvalidOperationException\s*\(/g;
    let m;
    while ((m = invRe.exec(stripped)) !== null) {
      let depth = 1;
      let idx = m.index + m[0].length;
      while (idx < stripped.length && depth > 0) {
        if (stripped[idx] === '(') depth += 1;
        else if (stripped[idx] === ')') depth -= 1;
        idx += 1;
      }
      const argText = stripped.slice(m.index + m[0].length, idx - 1);
      if (/\.Error\b/.test(argText) && !/\bCoreMessageResolver\./.test(argText)) {
        const lineNo = stripped.slice(0, m.index).split('\n').length;
        hits.push(`Raw InvalidOperationException(*.Error): ${path.relative(repoRoot, file)}:${lineNo}: ${argText.replace(/\s+/g, ' ').trim()}`);
      }
    }
  }

  assert.deepEqual(hits, [], `Found WinUI 3 gate violations:\n${hits.join('\n')}`);
});

// ============================================================================
// G3: Shared Cross-Language Test Vectors (dual-ui-vectors.json)
// ============================================================================

test('G3-1: all 23 VmState vectors match isVmPoweredOff, isVmPoweredOffOrRunning, isRunning, and isVmRunningState', () => {
  assert.equal(vectors.vmStates.length, 23);
  for (const entry of vectors.vmStates) {
    const vm = { id: `vm-${entry.state}`, state: entry.state };
    assert.equal(vmStateMod.isVmPoweredOff(vm), entry.isPoweredOff, `isVmPoweredOff(${entry.state})`);
    assert.equal(vmStateMod.isVmPoweredOffOrRunning(vm), entry.isPoweredOffOrRunning, `isVmPoweredOffOrRunning(${entry.state})`);
    assert.equal(vmStateMod.normalizeVmStateKey(entry.state) === 'running', entry.isRunning, `isRunning(${entry.state})`);
    assert.equal(vmStateMod.isVmRunningState(entry.state), entry.isActiveOrTransitional, `isVmRunningState(${entry.state})`);
    assert.equal(vmStateMod.isVmRunningState(vm), entry.isActiveOrTransitional, `isVmRunningState(vm:${entry.state})`);
  }
});

test('G3-2: all stateMatrixFields across all 23 VmStates match getVmFieldCondition and honor server snapshot override', () => {
  const allStates = vectors.vmStates.map((v) => v.state);
  assert.ok(vectors.stateMatrixFields.length > 0);
  for (const spec of vectors.stateMatrixFields) {
    const allowed = new Set(spec.allowedStates);
    for (const st of allStates) {
      const vm = {
        id: `vm-${spec.id}-${st}`,
        state: st,
        generation: spec.context?.generation ?? 2,
        version: spec.context?.vmVersion ?? '12.0'
      };
      const expected = allowed.has(st);
      const localCond = vmCondMod.getVmFieldCondition(vm, spec.context, spec.fieldKey);
      assert.equal(localCond.source, 'local', `${spec.id} [${st}] should resolve locally`);
      assert.equal(
        localCond.canModify,
        expected,
        `${spec.id} (${spec.fieldKey}) on ${st}: expected canModify=${expected}, got ${localCond.canModify} (${localCond.reasonCode})`
      );

      // Authoritative server snapshot MUST override local evaluation in both directions!
      const flipped = !expected;
      const detailWithServer = {
        ...spec.context,
        conditions: {
          vmId: vm.id,
          state: st,
          vmRevision: 'deadbeef01020304',
          fields: {
            [spec.fieldKey]: {
              available: true,
              canModify: flipped,
              reasonCode: flipped ? 'None' : 'ServerPolicyOverride',
              reasonArgs: [],
              reason: flipped ? '' : 'Server override lock',
              requiredState: flipped ? null : 'PoweredOff',
              isHardUnsupported: false
            }
          }
        }
      };
      const serverCond = vmCondMod.getVmFieldCondition(vm, detailWithServer, spec.fieldKey, () => ({
        canModify: expected,
        reason: 'Local fallback should be ignored'
      }));
      assert.equal(serverCond.source, 'server', `${spec.id} [${st}] server snapshot source`);
      assert.equal(serverCond.canModify, flipped, `${spec.id} [${st}] server snapshot must override local`);
      if (!flipped) {
        assert.equal(serverCond.reason, 'Server override lock');
      }
    }
  }

  // Verify normalizeWorkspaceConditions handles ApiResponse wrapper, PascalCase, and blocks __proto__
  const wrapped = vmCondMod.normalizeWorkspaceConditions({
    Success: true,
    HasData: true,
    Data: {
      VmId: '11111111-2222-3333-4444-555555555555',
      State: 'Running',
      Generation: 2,
      ConfigurationVersion: '12.0',
      VmRevision: 'a1b2c3d4e5f60708',
      Fields: {
        'Power.EnableHibernation': {
          Available: true,
          CanModify: false,
          ReasonCode: 'PoweredOffRequired',
          ReasonArgs: [],
          Reason: '需要先关闭虚拟机',
          RequiredState: 'PoweredOff',
          IsHardUnsupported: false
        },
        constructor: { CanModify: true }
      }
    }
  });
  assert.equal(wrapped.vmRevision, 'a1b2c3d4e5f60708');
  assert.equal(wrapped.fields['Power.EnableHibernation'].canModify, false);
  assert.equal(wrapped.fields['Power.EnableHibernation'].source, 'server');
  assert.equal(Object.prototype.hasOwnProperty.call(wrapped.fields, 'constructor'), false);
  assert.equal(vmCondMod.normalizeWorkspaceConditions({ Success: false, Data: { Fields: {} } }), null);
});

test('G3-3: all scenarioFieldConditions match evaluateLocalFieldCondition and getVmFieldCondition', () => {
  assert.ok(vectors.scenarioFieldConditions.length > 0);
  for (const sc of vectors.scenarioFieldConditions) {
    const vm = {
      id: `vm-${sc.id}`,
      state: sc.state,
      generation: sc.context?.generation ?? 2,
      version: sc.context?.vmVersion ?? '12.0'
    };
    const direct = vmCondMod.evaluateLocalFieldCondition(sc.fieldKey, vm, sc.context);
    const viaGetter = vmCondMod.getVmFieldCondition(vm, sc.context, sc.fieldKey);
    assert.equal(
      direct.canModify,
      sc.expectedCanModify,
      `scenario ${sc.id} (${sc.fieldKey} @ ${sc.state}): expected ${sc.expectedCanModify}, got ${direct.canModify}`
    );
    assert.equal(viaGetter.canModify, sc.expectedCanModify, `getVmFieldCondition scenario ${sc.id}`);
  }
});

test('G3-4: all errorCleaning vectors match cleanNoticeText and formatNoticePayload', () => {
  assert.ok(vectors.errorCleaning.length > 0);
  for (const vec of vectors.errorCleaning) {
    const formatted = noticeMod.formatNoticePayload(vec.raw, '', { culture: vec.culture });
    const cleaned = noticeMod.cleanNoticeText(vec.raw, { culture: vec.culture });
    assert.equal(formatted.summary, vec.expectedSummary, `[${vec.id}] summary mismatch`);
    if (vec.expectedDetail !== undefined) {
      assert.equal(formatted.detail, vec.expectedDetail, `[${vec.id}] detail mismatch`);
      assert.equal(cleaned, vec.expectedDetail, `[${vec.id}] cleanNoticeText mismatch`);
    }
    for (const needle of vec.detailMustContain || []) {
      assert.ok(
        formatted.detail.includes(needle),
        `[${vec.id}] detail must contain ${JSON.stringify(needle)}, got:\n${formatted.detail}`
      );
    }
    for (const forbidden of vec.mustNotContain || []) {
      assert.equal(
        formatted.summary.includes(forbidden),
        false,
        `[${vec.id}] summary must not contain ${JSON.stringify(forbidden)}: ${formatted.summary}`
      );
      assert.equal(
        formatted.detail.includes(forbidden),
        false,
        `[${vec.id}] detail must not contain ${JSON.stringify(forbidden)}: ${formatted.detail}`
      );
    }
  }
});

test('G3-5: all binaryStorageUnits vectors match vm-conditions and storage-helpers formatters', () => {
  for (const c of vectors.binaryStorageUnits.fromBytes) {
    assert.equal(vmCondMod.formatBinaryBytes(c.bytes, c.maxDecimals), c.expected, `formatBinaryBytes(${c.bytes})`);
    assert.equal(storageHelpersMod.formatStorageBytesBinary(c.bytes, c.maxDecimals), c.expected, `formatStorageBytesBinary(${c.bytes})`);
  }
  for (const c of vectors.binaryStorageUnits.fromGiB) {
    assert.equal(vmCondMod.formatBinaryFromGiB(c.gib, c.decimals), c.expected, `formatBinaryFromGiB(${c.gib})`);
    assert.equal(storageHelpersMod.formatStorageFromGiBBinary(c.gib, c.decimals), c.expected, `formatStorageFromGiBBinary(${c.gib})`);
  }
  for (const c of vectors.binaryStorageUnits.normalizeText) {
    assert.equal(vmCondMod.normalizeBinaryStorageUnitText(c.input), c.expected, `normalizeBinaryStorageUnitText(${c.input})`);
    assert.equal(storageHelpersMod.toBinaryStorageUnitText(c.input), c.expected, `toBinaryStorageUnitText(${c.input})`);
  }
  // Demo comma-formatted 2TB physical disk also promotes cleanly
  assert.equal(storageHelpersMod.toBinaryStorageUnitText('1,863.0 GB'), '1.8 TiB');
});

test('G3-6: all umaVram vectors match UMA_VRAM_THRESHOLD_BYTES, isUmaSharedVram, and getUmaSharedVramLabel', () => {
  assert.equal(vmCondMod.UMA_VRAM_THRESHOLD_BYTES, vectors.umaVram.thresholdBytes);
  for (const c of vectors.umaVram.cases) {
    const actual = vmCondMod.isUmaSharedVram({
      dedicatedBytes: c.dedicatedBytes,
      dedicatedGiB: c.dedicatedGiB,
      dedicatedMiB: c.dedicatedMiB
    });
    assert.equal(actual, c.expectedSharedVram, `isUmaSharedVram(${JSON.stringify(c)})`);
    if (c.zhLabel) {
      assert.equal(vmCondMod.getUmaSharedVramLabel('zh-CN'), c.zhLabel);
    }
    if (c.enLabel) {
      assert.equal(vmCondMod.getUmaSharedVramLabel('en'), c.enLabel);
      assert.equal(vmCondMod.getUmaSharedVramLabel('en-US'), c.enLabel);
    }
  }
});

// ============================================================================
// M3: Authoritative Fixtures, Tokens Zero-Drift, .resx & EN_DICT 100% Gates
// ============================================================================

function normalizeArgbHex(raw) {
  const s = String(raw ?? '').trim();
  const hex6 = s.match(/^#([0-9a-fA-F]{6})$/);
  if (hex6) return `#FF${hex6[1].toUpperCase()}`;
  const hex8 = s.match(/^#([0-9a-fA-F]{8})$/);
  if (hex8) return `#${hex8[1].toUpperCase()}`;
  return null;
}

function cssColorToArgbHex(raw) {
  const s = String(raw ?? '').replace(/\/\*[\s\S]*?\*\//g, '').trim();
  const hex6 = s.match(/^#([0-9a-fA-F]{6})$/);
  if (hex6) return `#FF${hex6[1].toUpperCase()}`;
  const hex8 = s.match(/^#([0-9a-fA-F]{8})$/);
  if (hex8) {
    // CSS 8-digit hex is #RRGGBBAA; convert to XAML/Tokens #AARRGGBB.
    const h = hex8[1].toUpperCase();
    return `#${h.slice(6, 8)}${h.slice(0, 6)}`;
  }
  const rgbaComma = s.match(
    /^rgba?\(\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)\s*,\s*(\d+(?:\.\d+)?)(?:\s*,\s*(\d+(?:\.\d+)?)(%?))?\s*\)$/i
  );
  const rgbaSlash = !rgbaComma
    ? s.match(
        /^rgba?\(\s*(\d+(?:\.\d+)?)\s+(\d+(?:\.\d+)?)\s+(\d+(?:\.\d+)?)(?:\s*\/\s*(\d+(?:\.\d+)?)(%?))?\s*\)$/i
      )
    : null;
  const m = rgbaComma || rgbaSlash;
  if (!m) return null;
  const r = Math.max(0, Math.min(255, Math.round(Number(m[1]))));
  const g = Math.max(0, Math.min(255, Math.round(Number(m[2]))));
  const b = Math.max(0, Math.min(255, Math.round(Number(m[3]))));
  let alpha = 1;
  if (m[4] !== undefined) {
    alpha = m[5] === '%' ? Number(m[4]) / 100 : Number(m[4]);
  }
  const a = Math.max(0, Math.min(255, Math.round(alpha * 255)));
  const hx = (n) => n.toString(16).toUpperCase().padStart(2, '0');
  return `#${hx(a)}${hx(r)}${hx(g)}${hx(b)}`;
}

function parseXamlThemeBrushes(xamlSource, themeKey) {
  const re = new RegExp(`<ResourceDictionary\\s+x:Key="${themeKey}">([\\s\\S]*?)</ResourceDictionary>`);
  const match = xamlSource.match(re);
  assert.ok(match, `Missing ResourceDictionary x:Key="${themeKey}" in Styles.xaml`);
  const out = Object.create(null);
  const brushRe = /<SolidColorBrush\s+[^>]*x:Key="([^"]+)"[^>]*Color="([^"]+)"[^>]*\/?>/g;
  let m;
  while ((m = brushRe.exec(match[1])) !== null) {
    const argb = normalizeArgbHex(m[2]);
    if (argb) out[m[1]] = argb;
  }
  return out;
}

function parseCssThemeVars(cssSource, selectorPredicate) {
  const out = Object.create(null);
  const cleaned = cssSource.replace(/\/\*[\s\S]*?\*\//g, '');
  const ruleRe = /([^{}]+)\{([^{}]*)\}/g;
  let m;
  while ((m = ruleRe.exec(cleaned)) !== null) {
    const selector = m[1].trim();
    if (!selectorPredicate(selector)) continue;
    const body = m[2];
    const varRe = /--([A-Za-z0-9_-]+)\s*:\s*([^;]+);/g;
    let vm;
    while ((vm = varRe.exec(body)) !== null) {
      const argb = cssColorToArgbHex(vm[2]);
      if (argb) out[vm[1]] = argb;
    }
  }
  return out;
}

function decodeJsStringLiteral(quote, body) {
  if (quote === '"') {
    try {
      return JSON.parse(`"${body}"`);
    } catch {
      // Fall through to manual unescape
    }
  }
  return body
    .replace(/\\n/g, '\n')
    .replace(/\\r/g, '\r')
    .replace(/\\t/g, '\t')
    .replace(/\\u\{([0-9a-fA-F]+)\}/g, (_, h) => String.fromCodePoint(parseInt(h, 16)))
    .replace(/\\u([0-9a-fA-F]{4})/g, (_, h) => String.fromCharCode(parseInt(h, 16)))
    .replace(/\\x([0-9a-fA-F]{2})/g, (_, h) => String.fromCharCode(parseInt(h, 16)))
    .replace(/\\(['"`\\])/g, '$1');
}

function decodeHtmlAttrEntities(text) {
  return String(text ?? '')
    .replace(/&quot;/g, '"')
    .replace(/&#39;/g, "'")
    .replace(/&apos;/g, "'")
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&amp;/g, '&');
}

test('M3-1: Contracts/Fixtures/*.json completeness, canonical states, conditions snapshots, and clean error samples', () => {
  const fixturesDir = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'Fixtures');
  const requiredFiles = [
    'workspace-fixtures.json',
    'default.json',
    'saved-shielded.json',
    'suspended-gen2.json',
    'off-gen1-x64.json',
    'error-samples.json'
  ];
  const parsedFiles = {};
  for (const name of requiredFiles) {
    const full = path.join(fixturesDir, name);
    assert.ok(fs.existsSync(full), `Missing required M3 fixture file: ${path.relative(repoRoot, full)}`);
    parsedFiles[name] = JSON.parse(fs.readFileSync(full, 'utf8'));
  }

  const bundle = parsedFiles['workspace-fixtures.json'];
  assert.equal(bundle.schemaVersion, 1, 'workspace-fixtures.json schemaVersion must be 1');
  const canonicalStates = new Set(vmStateMod.CANONICAL_VM_STATES);
  const presetIds = ['default', 'saved-shielded', 'suspended-gen2', 'off-gen1-x64'];

  for (const presetId of presetIds) {
    const preset = bundle.presets?.[presetId];
    assert.ok(preset && typeof preset === 'object', `Missing preset "${presetId}" in workspace-fixtures.json`);
    assert.ok(Array.isArray(preset.vms) && preset.vms.length > 0, `Preset "${presetId}" must contain at least 1 VM`);
    const standalone = parsedFiles[`${presetId}.json`];
    const standalonePreset = standalone.preset || standalone;
    assert.equal(standalonePreset.id, presetId, `${presetId}.json id mismatch`);
    assert.equal(standalonePreset.vms?.length, preset.vms.length, `${presetId}.json VM count mismatch vs bundle`);

    for (const vm of preset.vms) {
      assert.ok(canonicalStates.has(vm.state), `${presetId}/${vm.id}: non-canonical VmState "${vm.state}"`);
      assert.ok(vm.conditions && typeof vm.conditions === 'object', `${presetId}/${vm.id}: missing conditions snapshot`);
      assert.match(
        String(vm.conditions.vmRevision || ''),
        /^[0-9a-f]{16}$/i,
        `${presetId}/${vm.id}: vmRevision must be 16 hex chars, got "${vm.conditions.vmRevision}"`
      );
      const fieldCount = Object.keys(vm.conditions.fields || {}).length;
      assert.ok(fieldCount >= 100, `${presetId}/${vm.id}: expected >= 100 condition fields, got ${fieldCount}`);
    }
  }

  // default preset VMs
  const defByName = Object.fromEntries(bundle.presets.default.vms.map((v) => [v.name, v]));
  assert.equal(defByName.test?.state, 'Running');
  assert.equal(defByName.test?.generation, 2);
  assert.equal(defByName['Windows11-ARM64']?.state, 'PoweredOff');
  assert.equal(defByName['Windows11-ARM64']?.generation, 2);
  assert.equal(defByName['Win7-Gen1']?.state, 'PoweredOff');
  assert.equal(defByName['Win7-Gen1']?.generation, 1);

  // saved-shielded primary VM
  const savedPreset = bundle.presets['saved-shielded'];
  const savedVm = savedPreset.vms.find((v) => v.id === savedPreset.defaultVmId) || savedPreset.vms[0];
  assert.equal(savedVm.state, 'Saved');
  assert.equal(savedVm.security?.shielded, true);
  assert.equal(savedVm.conditions.fields['Power.BatteryEnabled']?.canModify, false);
  assert.equal(savedVm.conditions.fields['Security.SecureBoot']?.canModify, false);
  assert.equal(savedVm.conditions.fields['Console.BasicEnabled']?.canModify, false);

  // suspended-gen2 primary VM
  const suspPreset = bundle.presets['suspended-gen2'];
  const suspVm = suspPreset.vms.find((v) => v.id === suspPreset.defaultVmId) || suspPreset.vms[0];
  assert.equal(suspVm.state, 'Suspended');
  assert.ok((suspVm.checkpoints?.nodes?.length ?? 0) >= 3, 'suspended-gen2 primary VM must have >= 3 checkpoint nodes');
  assert.equal(suspVm.conditions.fields['Processor.Limit']?.canModify, false);
  assert.equal(suspVm.conditions.fields['Memory.Weight']?.canModify, false);

  // off-gen1-x64 primary VM
  const offGen1Preset = bundle.presets['off-gen1-x64'];
  const offGen1Vm = offGen1Preset.vms.find((v) => v.id === offGen1Preset.defaultVmId) || offGen1Preset.vms[0];
  assert.equal(offGen1Vm.state, 'PoweredOff');
  assert.equal(offGen1Vm.generation, 1);
  assert.equal(offGen1Vm.conditions.fields['Network.AddLegacy']?.canModify, true);
  assert.equal(offGen1Vm.conditions.fields['Security.SecureBoot']?.canModify, false);
  assert.equal(offGen1Vm.conditions.fields['Console.BasicEnabled']?.canModify, false);

  // errorSamples (in both bundle and standalone error-samples.json)
  const standaloneErrors = parsedFiles['error-samples.json'].errorSamples || parsedFiles['error-samples.json'];
  for (const [label, dict] of [['bundle.errorSamples', bundle.errorSamples], ['error-samples.json', standaloneErrors]]) {
    assert.ok(dict && typeof dict === 'object', `Missing ${label}`);
    for (const key of ['wmi-battery-running', 'access-denied', 'outcome-unknown']) {
      const sample = dict[key];
      assert.ok(sample && typeof sample === 'object', `${label}: missing sample "${key}"`);
      for (const field of ['summary', 'detail', 'summaryEn', 'detailEn']) {
        const val = sample[field];
        if (field === 'summary' || field === 'detail') {
          assert.ok(typeof val === 'string' && val.trim().length > 0, `${label}.${key}.${field} must be non-empty`);
        }
        if (typeof val === 'string' && val.length > 0) {
          assert.equal(val.includes('%%2147749889'), false, `${label}.${key}.${field} leaked %%2147749889`);
          assert.equal(/\n。/.test(val), false, `${label}.${key}.${field} contains orphan leading period`);
          assert.equal(FORBIDDEN_UI_PUNCT_RE.test(stripXmlEntities(val)), false, `${label}.${key}.${field} contains forbidden punctuation: ${val}`);
        }
      }
    }
  }
});

test('M3-2: FixtureTransport multi-preset resolution and authoritative server-source condition wiring', async () => {
  const fixtureMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'fixture-transport.js')).href);

  assert.deepEqual([...fixtureMod.FIXTURE_PRESET_NAMES], ['default', 'saved-shielded', 'suspended-gen2', 'off-gen1-x64']);
  assert.equal(fixtureMod.resolveFixturePresetName('?fixture=saved-shielded'), 'saved-shielded');
  assert.equal(fixtureMod.resolveFixturePresetName('?fixture=suspended-gen2'), 'suspended-gen2');
  assert.equal(fixtureMod.resolveFixturePresetName('?fixture=off-gen1-x64'), 'off-gen1-x64');
  assert.equal(fixtureMod.resolveFixturePresetName('?fixture=default&theme=dark'), 'default');
  assert.equal(fixtureMod.resolveFixturePresetName('?fixture=does-not-exist'), 'default');
  assert.equal(fixtureMod.resolveFixturePresetName('?fixture=__proto__'), 'default');
  assert.equal(fixtureMod.resolveFixturePresetName(''), 'default');

  for (const presetName of fixtureMod.FIXTURE_PRESET_NAMES) {
    const transport = fixtureMod.createFixtureTransport(`?fixture=${presetName}`);
    assert.equal(transport.presetId, presetName);
    const vms = transport.listVms();
    assert.ok(vms.length > 0, `Preset ${presetName} returned no VMs`);
    assert.ok(vms.some((v) => v.id === transport.defaultVmId), `Preset ${presetName} missing defaultVmId ${transport.defaultVmId}`);

    for (const vm of vms) {
      const detail = transport.getVmDetail(vm.id);
      assert.ok(detail, `Preset ${presetName}: getVmDetail(${vm.id}) returned null`);
      assert.ok(detail.conditions?.fields, `Preset ${presetName}/${vm.id}: missing normalized conditions`);
      assert.match(detail.vmRevision, /^[0-9a-f]{16}$/i);

      const expectedBattery = detail.conditions.fields['Power.BatteryEnabled'];
      assert.ok(expectedBattery, `Preset ${presetName}/${vm.id}: missing Power.BatteryEnabled condition`);
      const resolved = vmCondMod.getVmFieldCondition(vm, detail, 'Power.BatteryEnabled');
      assert.equal(resolved.source, 'server', `Preset ${presetName}/${vm.id}: must resolve from authoritative snapshot`);
      assert.equal(resolved.canModify, expectedBattery.canModify, `Preset ${presetName}/${vm.id}: canModify mismatch`);
      assert.equal(resolved.reason, expectedBattery.reason, `Preset ${presetName}/${vm.id}: exact C# reason mismatch`);
    }

    for (const errKey of ['wmi-battery-running', 'access-denied', 'outcome-unknown']) {
      const sample = transport.getErrorSample(errKey);
      assert.ok(sample && sample.summary.length > 0 && sample.detail.length > 0, `Missing error sample ${errKey}`);
    }
  }
});

test('M3-3: Contracts/Tokens.json <-> Styles.xaml <-> 01-tokens-shell.css zero-drift ARGB & glyph gate', () => {
  const tokensPath = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'Tokens.json');
  const stylesPath = path.join(repoRoot, 'src', 'ExHyperV.App', 'Assets', 'Styles.xaml');
  const cssPath = path.join(wowRoot, 'styles', 'ui-design', '01-tokens-shell.css');

  assert.ok(fs.existsSync(tokensPath), 'Missing src/ExHyperV.Core/Contracts/Tokens.json');
  const tokens = JSON.parse(fs.readFileSync(tokensPath, 'utf8'));

  assert.ok(tokens.brushes?.dark && Object.keys(tokens.brushes.dark).length > 0, 'Tokens.json brushes.dark missing/empty');
  assert.ok(tokens.brushes?.light && Object.keys(tokens.brushes.light).length > 0, 'Tokens.json brushes.light missing/empty');
  assert.ok(tokens.radii && Object.keys(tokens.radii).length > 0, 'Tokens.json radii missing/empty');
  assert.ok(tokens.fontSizes && Object.keys(tokens.fontSizes).length > 0, 'Tokens.json fontSizes missing/empty');
  assert.ok(tokens.spacing && Object.keys(tokens.spacing).length > 0, 'Tokens.json spacing missing/empty');
  assert.ok(tokens.glyphs && Object.keys(tokens.glyphs).length > 0, 'Tokens.json glyphs missing/empty');

  const validFonts = new Set(
    tokens.fonts && typeof tokens.fonts === 'object'
      ? Object.keys(tokens.fonts)
      : ['SegoeFluent', 'FluentSystem', 'FluentSystemFilled']
  );
  for (const requiredGlyph of ['RedEye', 'Hide', 'PowerButton', 'Settings', 'ChevronDown']) {
    const g = tokens.glyphs[requiredGlyph];
    assert.ok(g && typeof g === 'object', `Tokens.json missing required glyph "${requiredGlyph}"`);
    assert.ok(validFonts.has(g.font), `Glyph "${requiredGlyph}" has invalid font tag "${g.font}"`);
    assert.ok(typeof g.char === 'string' && g.char.length > 0, `Glyph "${requiredGlyph}" has empty char`);
  }
  for (const [glyphName, g] of Object.entries(tokens.glyphs)) {
    assert.ok(validFonts.has(g?.font), `Glyph "${glyphName}" has invalid font tag "${g?.font}"`);
  }

  const xamlSrc = fs.readFileSync(stylesPath, 'utf8');
  const cssSrc = fs.readFileSync(cssPath, 'utf8');
  const xamlDark = parseXamlThemeBrushes(xamlSrc, 'Default');
  const xamlLight = parseXamlThemeBrushes(xamlSrc, 'Light');
  const cssDark = parseCssThemeVars(cssSrc, (sel) => sel.includes('.winui-window') && !sel.includes('data-theme="light"'));
  const cssLight = parseCssThemeVars(cssSrc, (sel) => sel.includes('.winui-window[data-theme="light"]'));

  const drifts = [];
  for (const [themeName, tokenMap, xamlMap, cssMap] of [
    ['dark', tokens.brushes.dark, xamlDark, cssDark],
    ['light', tokens.brushes.light, xamlLight, cssLight]
  ]) {
    for (const [brushKey, rawExpected] of Object.entries(tokenMap)) {
      const expectedHex = normalizeArgbHex(
        typeof rawExpected === 'string' ? rawExpected : (rawExpected?.argb ?? rawExpected?.hex ?? rawExpected?.color ?? rawExpected?.value)
      );
      assert.ok(expectedHex, `Tokens.json brushes.${themeName}.${brushKey} is not a valid hex color: ${JSON.stringify(rawExpected)}`);

      const cssActual = cssMap[brushKey];
      if (!cssActual) {
        drifts.push(`[${themeName}] CSS missing --${brushKey} (expected ${expectedHex})`);
      } else if (cssActual !== expectedHex) {
        drifts.push(`[${themeName}] CSS --${brushKey} drift: expected ${expectedHex}, got ${cssActual}`);
      }

      if (Object.prototype.hasOwnProperty.call(xamlMap, brushKey)) {
        const xamlActual = xamlMap[brushKey];
        if (xamlActual !== expectedHex) {
          drifts.push(`[${themeName}] Styles.xaml ${brushKey} drift: expected ${expectedHex}, got ${xamlActual}`);
        }
      }
    }
  }

  assert.deepEqual(drifts, [], `Detected token ARGB drift (must be 0):\n${drifts.join('\n')}`);
});

test('M3-4: .resx 100% key symmetry, non-empty values, and zero forbidden punctuation across all assemblies', () => {
  const resxPairs = [
    ['src/ExHyperV.App/Localization/Strings.resx', 'src/ExHyperV.App/Localization/Strings.zh-CN.resx'],
    ['src/ExHyperV.Core/Properties/RuntimeStrings.resx', 'src/ExHyperV.Core/Properties/RuntimeStrings.zh-CN.resx'],
    ['src/ExHyperV.Server/Localization/Strings.resx', 'src/ExHyperV.Server/Localization/Strings.zh-CN.resx'],
    ['src/ExHyperV.Mcp/Localization/Strings.resx', 'src/ExHyperV.Mcp/Localization/Strings.zh-CN.resx']
  ];

  const parseResx = (absPath) => {
    assert.ok(fs.existsSync(absPath), `Missing .resx file: ${path.relative(repoRoot, absPath)}`);
    const content = fs.readFileSync(absPath, 'utf8');
    const map = new Map();
    const re = /<data\s+[^>]*name="([^"]+)"[^>]*>[\s\S]*?<value>([\s\S]*?)<\/value>/g;
    let m;
    while ((m = re.exec(content)) !== null) {
      assert.ok(!map.has(m[1]), 'Duplicate resource key ' + m[1] + ' in ' + path.relative(repoRoot, absPath));
      map.set(m[1], m[2]);
    }
    return map;
  };

  const placeholders = value => (value.match(/(?<!\{)\{\d+(?:[,:][^}]*)?\}(?!\})/g) ?? []).sort();
  const issues = [];
  for (const [enRel, zhRel] of resxPairs) {
    const enMap = parseResx(path.join(repoRoot, enRel));
    const zhMap = parseResx(path.join(repoRoot, zhRel));
    assert.ok(enMap.size > 0, `${enRel} has no <data> entries`);

    for (const k of enMap.keys()) {
      if (!zhMap.has(k)) issues.push(`Missing in ${zhRel}: ${k}`);
    }
    if (enRel.endsWith('/RuntimeStrings.resx')) {
      for (const [key, value] of enMap) {
        if (/[\u3400-\u9fff\uf900-\ufaff]/u.test(value)) issues.push('Unexpected CJK in English resource ' + key);
        if (zhMap.has(key)) assert.deepEqual(placeholders(value), placeholders(zhMap.get(key)), 'Placeholder mismatch in ' + key);
      }
    }
    for (const k of zhMap.keys()) {
      if (!enMap.has(k)) issues.push(`Missing in ${enRel}: ${k}`);
    }
    for (const [rel, map] of [[enRel, enMap], [zhRel, zhMap]]) {
      for (const [k, rawVal] of map.entries()) {
        if (String(rawVal ?? '').trim().length === 0) {
          issues.push(`Empty value in ${rel} [${k}]`);
          continue;
        }
        const scrubbed = stripXmlEntities(rawVal);
        if (!isAllowedPunctuationException(scrubbed) && FORBIDDEN_UI_PUNCT_RE.test(scrubbed)) {
          issues.push(`Forbidden punctuation in ${rel} [${k}]: ${rawVal}`);
        }
      }
    }
  }

  assert.deepEqual(issues, [], `Found .resx localization issues:\n${issues.join('\n')}`);
});

test('M3-5: ExHyperV.WoW 100% EN_DICT bilingual coverage, non-empty values, and zero forbidden punctuation', () => {
  const CJK_RE = /[\u4E00-\u9FFF]/;
  const sourceFiles = walkFiles(wowRoot, (f) => {
    const base = path.basename(f);
    if (['i18n-en.js', 'i18n-core.g.js', 'fluent-glyph-fallback.js'].includes(base)) return false;
    return /\.(js|astro|ts)$/i.test(base);
  });
  assert.ok(sourceFiles.length > 0, 'Expected ExHyperV.WoW source files');

  const extracted = new Map();
  const recordKey = (key, relFile) => {
    if (!key || !CJK_RE.test(key)) return;
    if (!extracted.has(key)) extracted.set(key, relFile);
  };

  const callRe = /(?<![.\w$])(?:t|tf|tk)\s*\(\s*(?:(['"])((?:\\.|(?!\1)[^\\\r\n])*)\1|`((?:\\.|[^\\`])*)`)/g;
  const attrRe = /\bdata-i18n(?:-(?:title|placeholder|aria-label))?\s*=\s*(["'])([^"']+)\1/g;

  for (const file of sourceFiles) {
    const raw = fs.readFileSync(file, 'utf8');
    const rel = path.relative(wowRoot, file);
    const scanText = file.endsWith('.astro') ? raw : stripJsComments(raw);

    callRe.lastIndex = 0;
    let m;
    while ((m = callRe.exec(scanText)) !== null) {
      if (m[3] !== undefined) {
        if (m[3].includes('${')) continue;
        recordKey(decodeJsStringLiteral('`', m[3]), rel);
      } else {
        recordKey(decodeJsStringLiteral(m[1], m[2]), rel);
      }
    }

    attrRe.lastIndex = 0;
    while ((m = attrRe.exec(scanText)) !== null) {
      recordKey(decodeHtmlAttrEntities(m[2]), rel);
    }
  }

  assert.ok(extracted.size > 500, `Expected >500 extracted CJK i18n keys, got ${extracted.size}`);

  const missing = [];
  for (const [key, relFile] of extracted.entries()) {
    if (!Object.prototype.hasOwnProperty.call(EN_DICT, key)) {
      missing.push(`${relFile}: ${JSON.stringify(key)}`);
    }
  }

  const badValues = [];
  for (const [zhKey, enVal] of Object.entries(EN_DICT)) {
    if (typeof enVal !== 'string' || enVal.trim().length === 0) {
      badValues.push(`Empty EN_DICT value for ${JSON.stringify(zhKey)}`);
      continue;
    }
    const scrubbed = stripXmlEntities(enVal);
    if (!isAllowedPunctuationException(scrubbed) && FORBIDDEN_UI_PUNCT_RE.test(scrubbed)) {
      badValues.push(`Forbidden punctuation in EN_DICT[${JSON.stringify(zhKey)}] => ${JSON.stringify(enVal)}`);
    }
  }

  assert.deepEqual(
    missing,
    [],
    `Found ${missing.length} missing EN_DICT key(s) (must be 0):\n${missing.slice(0, 40).join('\n')}${missing.length > 40 ? `\n... and ${missing.length - 40} more` : ''}`
  );
  assert.deepEqual(badValues, [], `Found invalid EN_DICT values:\n${badValues.join('\n')}`);
});

test('WoW translation sources and generated metadata match the Core contracts', async () => {
  const contracts = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts');
  const schemaBytes = fs.readFileSync(path.join(contracts, 'UiSchema.json'));
  const { glyphs } = JSON.parse(fs.readFileSync(path.join(contracts, 'Tokens.json'), 'utf8'));
  const { overrides } = JSON.parse(fs.readFileSync(path.join(contracts, 'i18n-wow-overrides.json'), 'utf8'));
  assert.equal(WOW_CORE_METADATA.schemaVersion, JSON.parse(schemaBytes).schemaVersion);
  assert.equal(WOW_CORE_METADATA.uiSchemaSha256, crypto.createHash('sha256').update(schemaBytes).digest('hex'));
  assert.equal(WOW_CORE_METADATA.tokenGlyphCount, Object.keys(glyphs).length);
  assert.equal(WOW_CORE_METADATA.overrideEntryCount, Object.keys(overrides).length);
  const audit = await runI18nSync();
  assert.deepEqual(audit.errors, []);
  assert.deepEqual(audit.missing, []);
  assert.equal(audit.totalDictKeys, Object.keys(EN_DICT).length);
  assert.deepEqual(syncWowData(), []);
});

// ============================================================================
// M4: UiSchema Sync, Console Toolbar Parity, and Bespoke Canvas Session Gates
// ============================================================================

function extractBalancedElementBlock(source, tagName, openTagMatchRe) {
  const escapedTag = tagName.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const tagRe = new RegExp(`<(\\/)?${escapedTag}\\b([^>]*)>`, 'gi');
  let startIdx = -1;
  let contentStart = -1;
  let depth = 0;
  let m;
  while ((m = tagRe.exec(source)) !== null) {
    const isClose = Boolean(m[1]);
    const attrs = m[2] || '';
    const isSelfClose = !isClose && /\/\s*$/.test(attrs);
    if (startIdx === -1) {
      if (!isClose && openTagMatchRe.test(attrs)) {
        startIdx = m.index;
        contentStart = tagRe.lastIndex;
        if (isSelfClose) return { openTag: m[0], inner: '', full: m[0], startIdx, endIdx: tagRe.lastIndex };
        depth = 1;
      }
      continue;
    }
    if (isClose) {
      depth -= 1;
      if (depth === 0) {
        return {
          inner: source.slice(contentStart, m.index),
          full: source.slice(startIdx, tagRe.lastIndex),
          startIdx,
          endIdx: tagRe.lastIndex
        };
      }
    } else if (!isSelfClose) {
      depth += 1;
    }
  }
  return null;
}

function listOpeningTags(fragment, tagName) {
  const escapedTag = tagName.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const re = new RegExp(`<${escapedTag}\\b([^>]*)>`, 'gi');
  const out = [];
  let m;
  while ((m = re.exec(fragment)) !== null) {
    out.push({ full: m[0], attrs: m[1] || '', index: m.index });
  }
  return out;
}

function countDirectChildElements(fragment) {
  const stripped = fragment.replace(/<!--[\s\S]*?-->/g, '');
  const tokenRe = /<(\/)?([A-Za-z_][\w:.-]*)\b([^>]*)>/g;
  let depth = 0;
  let count = 0;
  let m;
  while ((m = tokenRe.exec(stripped)) !== null) {
    const isClose = Boolean(m[1]);
    const attrs = m[3] || '';
    const isSelfClose = !isClose && /\/\s*$/.test(attrs);
    if (isClose) {
      depth = Math.max(0, depth - 1);
    } else {
      if (depth === 0) count += 1;
      if (!isSelfClose) depth += 1;
    }
  }
  return count;
}

function collectJsonStringPunctuationHits(value, jsonPath, hits) {
  if (typeof value === 'string') {
    const scrubbed = stripXmlEntities(value);
    if (!isAllowedPunctuationException(scrubbed) && FORBIDDEN_UI_PUNCT_RE.test(scrubbed)) {
      hits.push(`${jsonPath}: ${JSON.stringify(value)}`);
    }
    return;
  }
  if (Array.isArray(value)) {
    for (let i = 0; i < value.length; i += 1) {
      collectJsonStringPunctuationHits(value[i], `${jsonPath}[${i}]`, hits);
    }
    return;
  }
  if (value && typeof value === 'object') {
    for (const [k, v] of Object.entries(value)) {
      collectJsonStringPunctuationHits(v, `${jsonPath}.${k}`, hits);
    }
  }
}

test('M4-1: UiSchema.json matches WoW synced copy and UiSchemaCatalog.g.cs with 100% valid references', async () => {
  const sourceSchemaPath = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'UiSchema.json');
  const wowSchemaPath = path.join(wowScriptsRoot, 'ui-schema.json');
  const catalogPath = path.join(repoRoot, 'src', 'ExHyperV.App', 'UI', 'Schema', 'UiSchemaCatalog.g.cs');
  const defaultFixturePath = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'Fixtures', 'default.json');
  const tokensPath = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'Tokens.json');
  const apiPath = path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'API.json');
  const enResxPath = path.join(repoRoot, 'src', 'ExHyperV.App', 'Localization', 'Strings.resx');
  const zhResxPath = path.join(repoRoot, 'src', 'ExHyperV.App', 'Localization', 'Strings.zh-CN.resx');

  assert.ok(fs.existsSync(sourceSchemaPath), 'Missing src/ExHyperV.Core/Contracts/UiSchema.json');
  assert.ok(fs.existsSync(wowSchemaPath), 'Missing src/ExHyperV.WoW/scripts/ui-schema.json');
  assert.ok(fs.existsSync(catalogPath), 'Missing src/ExHyperV.App/UI/Schema/UiSchemaCatalog.g.cs');

  const sourceBuf = fs.readFileSync(sourceSchemaPath);
  const wowBuf = fs.readFileSync(wowSchemaPath);
  const hasBom = (buf) => buf.length >= 3 && buf[0] === 0xef && buf[1] === 0xbb && buf[2] === 0xbf;
  assert.equal(hasBom(sourceBuf), false, 'Contracts/UiSchema.json must not have UTF-8 BOM');
  assert.equal(hasBom(wowBuf), false, 'ui-schema.json must not have UTF-8 BOM');
  assert.equal(sourceBuf.includes(0x0d), false, 'Contracts/UiSchema.json must use LF line endings');
  assert.equal(wowBuf.includes(0x0d), false, 'ui-schema.json must use LF line endings');
  assert.equal(sourceBuf.equals(wowBuf), true, 'ui-schema.json must match Contracts/UiSchema.json byte-for-byte');

  const syncAudit = runUiSchemaSync({ write: false });
  assert.equal(syncAudit.ok, true, `runUiSchemaSync check failed: ${syncAudit.errors.join(', ')}`);

  const schema = JSON.parse(sourceBuf.toString('utf8'));
  assert.equal(schema.schemaVersion, 1, 'UiSchema.json schemaVersion must be 1');

  const expectedSha256 = crypto.createHash('sha256').update(sourceBuf).digest('hex');
  const catalogSrc = fs.readFileSync(catalogPath, 'utf8');
  assert.ok(
    catalogSrc.includes(`internal const string SourceSha256 = "${expectedSha256}"`),
    `UiSchemaCatalog.g.cs SourceSha256 must match ${expectedSha256}`
  );
  assert.ok(
    /^namespace ExHyperV\.App\.UI\.Schema\u003b\s*$/m.test(catalogSrc),
    'UiSchemaCatalog.g.cs must declare file-scoped namespace ExHyperV.App.UI.Schema'
  );
  assert.equal(/[\u3400-\u9fff]/.test(catalogSrc), false, 'UiSchemaCatalog.g.cs must contain zero CJK characters');
  assert.equal(
    /\b(?:System\.Reflection|JsonDocument|JsonSerializer)\b/.test(catalogSrc),
    false,
    'UiSchemaCatalog.g.cs must contain zero reflection or System.Text.Json references'
  );

  // Forbidden punctuation scan across all UiSchema.json string values
  const punctHits = [];
  collectJsonStringPunctuationHits(schema, '$', punctHits);
  assert.deepEqual(punctHits, [], `Found forbidden punctuation in UiSchema.json:\n${punctHits.join('\n')}`);

  // Reference sets
  const defaultFixture = JSON.parse(fs.readFileSync(defaultFixturePath, 'utf8'));
  const defaultVms = defaultFixture.preset?.vms || defaultFixture.vms || [];
  assert.ok(defaultVms.length > 0, 'Fixtures/default.json must contain at least one VM');
  const condFields = new Set(Object.keys(defaultVms[0].conditions?.fields || {}));

  const parseResxKeys = (absPath) => {
    const xml = fs.readFileSync(absPath, 'utf8');
    const keys = new Set();
    const re = /<data\s+[^>]*name="([^"]+)"[^>]*>[\s\S]*?<value>([\s\S]*?)<\/value>/g;
    let m;
    while ((m = re.exec(xml)) !== null) {
      keys.add(m[1]);
    }
    return keys;
  };
  const enResxKeys = parseResxKeys(enResxPath);
  const zhResxKeys = parseResxKeys(zhResxPath);

  const tokens = JSON.parse(fs.readFileSync(tokensPath, 'utf8'));
  const glyphKeys = new Set(Object.keys(tokens.glyphs || {}));

  const api = JSON.parse(fs.readFileSync(apiPath, 'utf8'));
  const apiByFull = new Map();
  const apiByShort = new Map();
  for (const t of api.types || []) {
    if (t.name) apiByFull.set(t.name, t);
    if (t.shortName) apiByShort.set(t.shortName, t);
  }

  const refIssues = [];
  const checkResx = (key, label) => {
    if (key === null || key === undefined) return;
    if (!enResxKeys.has(key)) refIssues.push(`Missing in Strings.resx: ${key} (${label})`);
    if (!zhResxKeys.has(key)) refIssues.push(`Missing in Strings.zh-CN.resx: ${key} (${label})`);
  };
  const checkGlyph = (key, label) => {
    if (key === null || key === undefined) return;
    if (!glyphKeys.has(key)) refIssues.push(`Missing glyph in Tokens.json: ${key} (${label})`);
  };

  for (const [groupName, items] of Object.entries(schema.navigation || {})) {
    for (const item of items) {
      checkResx(item.titleResxKey, `navigation.${groupName}.${item.id}`);
      checkGlyph(item.glyphKey, `navigation.${groupName}.${item.id}`);
    }
  }
  for (const slot of schema.consoleToolbar?.titlebarSlots || []) {
    checkGlyph(slot.glyphKey, `consoleToolbar.titlebarSlots.${slot.id}`);
  }
  for (const slot of schema.consoleToolbar?.fullscreenCapsuleSlots || []) {
    checkGlyph(slot.glyphKey, `consoleToolbar.fullscreenCapsuleSlots.${slot.id}`);
  }

  const schemaModeSectionIds = [];
  for (const section of schema.sections || []) {
    checkResx(section.titleResxKey, `sections.${section.id}.titleResxKey`);
    if (section.renderMode === 'schema') {
      schemaModeSectionIds.push(section.id);
    }
    for (const item of section.items || []) {
      const loc = `sections.${section.id}.${item.id}`;
      if (!condFields.has(item.conditionKey)) {
        refIssues.push(`Missing conditionKey in default.json vms[0]: ${item.conditionKey} (${loc})`);
      }
      checkResx(item.titleResxKey, `${loc}.titleResxKey`);
      checkResx(item.helpResxKey, `${loc}.helpResxKey`);
      checkGlyph(item.glyphKey, `${loc}.glyphKey`);

      if (item.writeApi !== null && item.writeApi !== undefined) {
        const dotIdx = String(item.writeApi).lastIndexOf('.');
        if (dotIdx <= 0) {
          refIssues.push(`Malformed writeApi ${JSON.stringify(item.writeApi)} (${loc})`);
        } else {
          const typeName = item.writeApi.slice(0, dotIdx);
          const methodName = item.writeApi.slice(dotIdx + 1);
          const typeObj = apiByFull.get(typeName) || apiByShort.get(typeName);
          const hasMethod = Boolean(typeObj && (typeObj.members || []).some((mem) => mem.name === methodName));
          if (!hasMethod) {
            refIssues.push(`Missing writeApi in API.json: ${item.writeApi} (${loc})`);
          }
        }
      }

      if (section.renderMode === 'schema') {
        for (const fieldName of ['zhTitle', 'zhHelp']) {
          const zhText = item[fieldName];
          if (typeof zhText !== 'string' || zhText.trim().length === 0) {
            refIssues.push(`Empty ${fieldName} on schema section item (${loc})`);
            continue;
          }
          const enVal = Object.prototype.hasOwnProperty.call(EN_DICT, zhText) ? EN_DICT[zhText] : null;
          if (typeof enVal !== 'string' || enVal.trim().length === 0) {
            refIssues.push(`Missing EN_DICT entry for ${fieldName} ${JSON.stringify(zhText)} (${loc})`);
          }
        }
      }
    }
  }
  for (const canvas of schema.bespokeCanvases || []) {
    checkResx(canvas.titleResxKey, `bespokeCanvases.${canvas.id}.titleResxKey`);
  }

  assert.deepEqual(
    schemaModeSectionIds,
    ['vm.advanced.power', 'vm.advanced.other', 'vm.vtpm.policies'],
    'Expected the 3 schema-rendered sections in UiSchema.json'
  );
  assert.deepEqual(refIssues, [], `Found invalid UiSchema.json references:\n${refIssues.join('\n')}`);

  // Smoke-test ui-schema-renderer.js for all 3 schema sections
  const rendererMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'ui-schema-renderer.js')).href);
  assert.equal(Object.isFrozen(rendererMod.getUiSchema()), true, 'getUiSchema() must return a frozen object');
  assert.throws(() => rendererMod.getUiSchemaSection('vm.nonexistent'));
  assert.throws(() => rendererMod.getUiSchemaField('vm.advanced.power', 'nonexistent'));

  const smokeVm = { id: 'vm-smoke', state: 'Running', generation: 2, version: '12.0' };
  const smokeDetail = {
    conditions: {
      vmId: 'vm-smoke',
      state: 'Running',
      vmRevision: '0123456789abcdef',
      fields: {
        'Power.EnableHibernation': {
          available: true,
          canModify: false,
          reasonCode: 'PoweredOffRequired',
          reasonArgs: [],
          reason: 'Server lock message',
          isHardUnsupported: false
        }
      }
    }
  };
  const hibField = rendererMod.getUiSchemaField('vm.advanced.power', 'hibernation');
  const hibCond = rendererMod.resolveSchemaFieldCondition(smokeVm, smokeDetail, hibField);
  assert.equal(hibCond.source, 'server');
  assert.equal(hibCond.canModify, false);
  assert.equal(hibCond.reason, 'Server lock message');

  for (const sectionId of ['vm.advanced.power', 'vm.advanced.other', 'vm.vtpm.policies']) {
    const sec = rendererMod.getUiSchemaSection(sectionId);
    const html = rendererMod.renderSchemaToggleCardsHtml(sectionId, {
      t: (s) => EN_DICT[s] || s,
      resolveItem: (item) => ({
        checked: item.span === 2,
        cond: rendererMod.resolveSchemaFieldCondition(smokeVm, smokeDetail, item, () => ({
          available: true,
          canModify: item.id !== 'hibernation' && item.id !== 'bootPciExpress' && item.id !== 'bindToHostTpm',
          reason: 'Locked in smoke test'
        }))
      })
    });
    const cards = html.split('\n').filter((line) => line.includes('isa-card'));
    assert.equal(cards.length, sec.items.length, `${sectionId}: expected ${sec.items.length} cards`);
    let lastPos = -1;
    sec.items.forEach((item, idx) => {
      const needle = `${item.wowDataAttr}="${item.wowSettingKey}"`;
      const pos = html.indexOf(needle);
      assert.ok(pos > lastPos, `${sectionId}: expected ${needle} in schema order`);
      lastPos = pos;
      assert.equal(cards[idx].includes('span-2'), item.span === 2, `${sectionId}.${item.id}: span-2 mismatch`);
    });
    assert.ok(cards[0].includes('is-disabled'), `${sectionId}: first card should reflect locked state`);
    assert.ok(cards[0].includes('aria-disabled="true"'), `${sectionId}: locked switch must include aria-disabled`);
  }

  // Verify attribute escaping against injection payloads
  const escapedHtml = rendererMod.renderSchemaToggleCardsHtml('vm.advanced.power', {
    t: () => '" autofocus><script>alert(1)</script>'
  });
  assert.equal(escapedHtml.includes('<script>'), false, 'Renderer must escape script tags');
  assert.equal(escapedHtml.includes('" autofocus>'), false, 'Renderer must escape attribute quotes');
});

test('M4-2: Console toolbar (10 slots / 12 buttons) and fullscreen capsule (5 default-visible) match UiSchema with zero legacy IDs', () => {
  const schema = JSON.parse(
    fs.readFileSync(path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'UiSchema.json'), 'utf8')
  );
  const toolbar = schema.consoleToolbar;
  assert.equal(toolbar.titlebarSlotCount, 10);
  assert.equal(toolbar.titlebarButtonCount, 12);
  assert.equal(toolbar.defaultVisibleCount, 5);
  assert.equal(toolbar.titlebarSlots.length, toolbar.titlebarSlotCount);
  assert.equal(toolbar.fullscreenCapsuleSlots.length, 12);

  const expectedXamlActions = toolbar.titlebarSlots.flatMap((slot) => slot.xamlNames);
  const expectedWowActions = toolbar.titlebarSlots.flatMap((slot) => slot.wowIds);
  assert.equal(1 + expectedXamlActions.length, toolbar.titlebarButtonCount);
  assert.equal(1 + expectedWowActions.length, toolbar.titlebarButtonCount);

  const expectedXamlCapsule = toolbar.fullscreenCapsuleSlots.map((slot) => slot.xamlName);
  const expectedWowCapsule = toolbar.fullscreenCapsuleSlots.map((slot) => slot.wowId);
  const expectedDefaultVisibleCount = toolbar.fullscreenCapsuleSlots.filter((slot) => slot.defaultVisible).length;
  assert.equal(expectedDefaultVisibleCount, toolbar.defaultVisibleCount);

  // 1. Parse ConsoleWindow.xaml
  const xamlPath = path.join(repoRoot, 'src', 'ExHyperV.App', 'UI', 'Pages', 'VirtualMachines', 'Console', 'ConsoleWindow.xaml');
  const xaml = fs.readFileSync(xamlPath, 'utf8');
  const switcherMatch = xaml.match(new RegExp(`<Button\\b[^>]*\\bx:Name="${toolbar.switcher.xamlName}"[^>]*>`));
  assert.ok(switcherMatch, `ConsoleWindow.xaml missing Switcher button x:Name="${toolbar.switcher.xamlName}"`);

  const xamlActionsBlock = extractBalancedElementBlock(xaml, 'StackPanel', /\bx:Name="Actions"/);
  assert.ok(xamlActionsBlock, 'ConsoleWindow.xaml missing <StackPanel x:Name="Actions">');
  assert.equal(
    countDirectChildElements(xamlActionsBlock.inner),
    toolbar.titlebarSlotCount,
    'ConsoleWindow.xaml Actions StackPanel must contain exactly 10 direct logical slots'
  );
  const actualXamlActions = listOpeningTags(xamlActionsBlock.inner, 'Button').map((tag) => {
    const m = tag.attrs.match(/\bx:Name="([^"]+)"/);
    assert.ok(m, `Unnamed Button inside ConsoleWindow.xaml Actions: ${tag.full}`);
    return m[1];
  });
  assert.deepEqual(actualXamlActions, expectedXamlActions, 'ConsoleWindow.xaml Actions button sequence mismatch');

  const xamlCapsuleBlock = extractBalancedElementBlock(xaml, 'Border', /\bx:Name="Capsule"/);
  assert.ok(xamlCapsuleBlock, 'ConsoleWindow.xaml missing <Border x:Name="Capsule">');
  const xamlCapsuleButtons = listOpeningTags(xamlCapsuleBlock.inner, 'Button');
  const actualXamlCapsule = xamlCapsuleButtons.map((tag) => {
    const m = tag.attrs.match(/\bx:Name="([^"]+)"/);
    assert.ok(m, `Unnamed Button inside ConsoleWindow.xaml Capsule: ${tag.full}`);
    return m[1];
  });
  assert.deepEqual(actualXamlCapsule, expectedXamlCapsule, 'ConsoleWindow.xaml Capsule button sequence mismatch');
  let xamlCapsuleVisible = 0;
  xamlCapsuleButtons.forEach((tag, idx) => {
    const isVisible = !/\bVisibility="Collapsed"/.test(tag.attrs);
    if (isVisible) xamlCapsuleVisible += 1;
    const slot = toolbar.fullscreenCapsuleSlots[idx];
    assert.equal(
      isVisible,
      Boolean(slot.defaultVisible),
      `ConsoleWindow.xaml Capsule button ${slot.xamlName} default visibility mismatch`
    );
  });
  assert.equal(xamlCapsuleVisible, toolbar.defaultVisibleCount);

  // 2. Parse VmConsoleView.astro
  const astroPath = path.join(wowRoot, 'components', 'VmConsoleView.astro');
  const astro = fs.readFileSync(astroPath, 'utf8');
  const titlebarBlock = extractBalancedElementBlock(astro, 'div', /\bid="consoleTitleBar"/);
  assert.ok(titlebarBlock, 'VmConsoleView.astro missing #consoleTitleBar');
  assert.match(
    titlebarBlock.inner,
    new RegExp(`<button\\b[^>]*\\bid="${toolbar.switcher.wowId}"[^>]*>`),
    `VmConsoleView.astro missing switcher button id="${toolbar.switcher.wowId}"`
  );

  const wowActionsBlock = extractBalancedElementBlock(titlebarBlock.inner, 'div', /\bclass="[^"]*\bconsole-actions-bar\b[^"]*"/);
  assert.ok(wowActionsBlock, 'VmConsoleView.astro missing .console-actions-bar');
  assert.equal(
    countDirectChildElements(wowActionsBlock.inner),
    toolbar.titlebarSlotCount,
    'VmConsoleView.astro .console-actions-bar must contain exactly 10 direct logical slots'
  );
  const actualWowActions = listOpeningTags(wowActionsBlock.inner, 'button').map((tag) => {
    const m = tag.attrs.match(/\bid="([^"]+)"/);
    assert.ok(m, `Button without id inside VmConsoleView.astro .console-actions-bar: ${tag.full}`);
    return m[1];
  });
  assert.deepEqual(actualWowActions, expectedWowActions, 'VmConsoleView.astro .console-actions-bar button sequence mismatch');

  const wowCapsuleBlock = extractBalancedElementBlock(astro, 'div', /\bid="consoleFsBar"/);
  assert.ok(wowCapsuleBlock, 'VmConsoleView.astro missing #consoleFsBar');
  const wowCapsuleButtons = listOpeningTags(wowCapsuleBlock.inner, 'button');
  const actualWowCapsule = wowCapsuleButtons.map((tag) => {
    const m = tag.attrs.match(/\bid="([^"]+)"/);
    assert.ok(m, `Button without id inside VmConsoleView.astro #consoleFsBar: ${tag.full}`);
    return m[1];
  });
  assert.deepEqual(actualWowCapsule, expectedWowCapsule, 'VmConsoleView.astro #consoleFsBar button sequence mismatch');
  let wowCapsuleVisible = 0;
  wowCapsuleButtons.forEach((tag, idx) => {
    const isVisible = !/(?:^|\s)hidden(?:\s*=|\s|\/|$)/.test(tag.attrs);
    if (isVisible) wowCapsuleVisible += 1;
    const slot = toolbar.fullscreenCapsuleSlots[idx];
    assert.equal(
      isVisible,
      Boolean(slot.defaultVisible),
      `VmConsoleView.astro #consoleFsBar button ${slot.wowId} default visibility mismatch`
    );
  });
  assert.equal(wowCapsuleVisible, toolbar.defaultVisibleCount);

  // 3. Scan App UI and WoW files for forbidden legacy console IDs
  const legacyIds = toolbar.forbiddenLegacyIds || [];
  assert.ok(legacyIds.length >= 8, 'Expected at least 8 forbiddenLegacyIds in UiSchema.json');
  const appUiFiles = walkFiles(path.join(repoRoot, 'src', 'ExHyperV.App', 'UI'), (f) => /\.(cs|xaml)$/i.test(f));
  const wowSchemaModule = path.join(wowRoot, 'data', 'ui-schema.js');
  const wowScanFiles = walkFiles(
    wowRoot,
    (f) => /\.(js|astro|ts|css)$/i.test(f) && f !== wowSchemaModule
  );
  const generatedCatalogPath = path.join(repoRoot, 'src', 'ExHyperV.App', 'UI', 'Schema', 'UiSchemaCatalog.g.cs');

  const hits = [];
  for (const file of [...appUiFiles, ...wowScanFiles]) {
    let content = fs.readFileSync(file, 'utf8');
    if (path.resolve(file) === path.resolve(generatedCatalogPath)) {
      // Strip only the auto-generated ForbiddenLegacyConsoleIds constant block so stray usages remain caught
      content = content.replace(
        /internal static readonly string\[\] ForbiddenLegacyConsoleIds = new string\[\]\s*\{[\s\S]*?\}\u003b/,
        ''
      );
    }
    for (const legacyId of legacyIds) {
      if (content.includes(legacyId)) {
        hits.push(`${path.relative(repoRoot, file)}: ${legacyId}`);
      }
    }
  }
  assert.deepEqual(hits, [], `Found forbidden legacy console IDs:\n${hits.join('\n')}`);
});

test('M4-3: Bespoke canvas Core session types exist as public contracts in API.json', () => {
  const schema = JSON.parse(
    fs.readFileSync(path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'UiSchema.json'), 'utf8')
  );
  const api = JSON.parse(
    fs.readFileSync(path.join(repoRoot, 'src', 'ExHyperV.Core', 'Contracts', 'API.json'), 'utf8')
  );

  const canvases = schema.bespokeCanvases || [];
  assert.equal(canvases.length, 6, `Expected 6 bespokeCanvases, got ${canvases.length}`);
  assert.deepEqual(
    canvases.map((c) => c.id),
    [
      'overview-charts',
      'host-network-topology',
      'vm-console-stream',
      'checkpoints-tree',
      'gpu-deployment-wizard',
      'pcie-assignment-wizard'
    ]
  );

  const apiByFull = new Map();
  for (const t of api.types || []) {
    if (t.name) apiByFull.set(t.name, t);
  }

  const checkedSessions = new Set();
  const missing = [];
  for (const canvas of canvases) {
    assert.ok(typeof canvas.winUiView === 'string' && canvas.winUiView.length > 0, `${canvas.id}: missing winUiView`);
    assert.ok(typeof canvas.wowModule === 'string' && canvas.wowModule.length > 0, `${canvas.id}: missing wowModule`);
    assert.ok(
      fs.existsSync(path.join(wowRoot, canvas.wowModule)),
      `${canvas.id}: wowModule does not exist under src/ExHyperV.WoW: ${canvas.wowModule}`
    );
    assert.ok(Array.isArray(canvas.coreSessions), `${canvas.id}: coreSessions must be an array`);
    for (const sessionType of canvas.coreSessions) {
      checkedSessions.add(sessionType);
      const entry = apiByFull.get(sessionType);
      if (!entry) {
        missing.push(`${canvas.id}: missing Core session type ${sessionType}`);
      } else if (!/^public\s+/.test(String(entry.signature || ''))) {
        missing.push(`${canvas.id}: Core session type ${sessionType} is not public (${entry.signature})`);
      }
    }
  }

  for (const required of [
    'ExHyperV.Services.VmPowerOperationSession',
    'ExHyperV.Services.GpuDeploymentSession',
    'ExHyperV.Services.PcieAssignmentSession',
    'ExHyperV.Services.VmPcieChangeSession'
  ]) {
    assert.ok(checkedSessions.has(required), `Expected required Core session ${required} in bespokeCanvases`);
  }
  assert.deepEqual(missing, [], `Invalid bespokeCanvas Core session contracts:\n${missing.join('\n')}`);
});

test('G5-1: WoW visibilitychange sync, scroll selectors, and host/VM edit protection hold', async () => {
  const hostPagePath = path.join(wowScriptsRoot, 'host', 'page.js');
  const hostPageSrc = fs.readFileSync(hostPagePath, 'utf8');
  for (const requiredSel of [
    '.tc-left-rail',
    '.tc-right-card',
    '.tc-canvas-body',
    '.vm-overview-scroll',
    '.settings-host-scroll',
    '.host-flat-scroll'
  ]) {
    assert.ok(hostPageSrc.includes(`'${requiredSel}'`), `Missing scroll selector ${requiredSel} in host/page.js`);
  }

  const serverAdapterSrc = readWowDomainSource('server-adapter.js', 'adapter');
  assert.ok(serverAdapterSrc.includes("addEventListener('visibilitychange'"), 'Missing visibilitychange listener in server-adapter.js');
  assert.ok(serverAdapterSrc.includes('SLOW_POLL_MS'), 'Missing low-frequency host/detail polling interval in server-adapter.js');
  assert.ok(serverAdapterSrc.includes('telemetryPausedByVisibility'), 'Missing telemetry pause flag in server-adapter.js');

  const vmDataSyncSrc = fs.readFileSync(path.join(wowScriptsRoot, 'app', 'vm-data-sync.js'), 'utf8');
  assert.ok(vmDataSyncSrc.includes('getSyncContext'), 'Missing getSyncContext hook in vm-data-sync.js');
  assert.ok(vmDataSyncSrc.includes('hasDirtyVmFormEdits'), 'Missing hasDirtyVmFormEdits guard in vm-data-sync.js');

  const hostStateMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'host', 'state.js')).href);
  const hostPageMod = await import(pathToFileURL(hostPagePath).href);
  try {
    hostPageMod.resetHostToDemo();
    hostStateMod.hostState.saved.macMin = '00-15-5D-01-00-00';
    hostStateMod.hostState.saved.macMax = '00-15-5D-01-FF-FF';
    hostStateMod.hostState.draft.macMin = 'AA-BB-CC-DD-EE-01';
    hostStateMod.hostState.draft.macMax = '00-15-5D-01-FF-FF';

    hostPageMod.applyLiveHostSnapshot({
      saved: { macMin: '00-15-5D-02-00-00', macMax: '00-15-5D-02-FF-FF' },
      policy: { numaSpanning: true },
      vmGroups: [{ id: '00000000-0000-0000-0000-000000000001', name: 'G1', vmIds: [] }]
    });

    assert.equal(hostStateMod.hostState.saved.macMin, '00-15-5D-02-00-00');
    assert.equal(hostStateMod.hostState.draft.macMin, 'AA-BB-CC-DD-EE-01');
    assert.equal(hostStateMod.hostState.draft.numaSpanning, true);
    assert.equal(hostStateMod.hostState.vmGroups.length, 1);
  } finally {
    hostPageMod.resetHostToDemo();
  }
});

test('G5-2: WoW console tabs, telemetry WS generation, and VM device sessions enforce stale cleanup', async () => {
  const sharedMod = await import(pathToFileURL(path.join(wowScriptsRoot, 'devices', 'shared.js')).href);
  let gpuReleased = 0;
  let pcieReleased = 0;
  let trailingClears = 0;
  const gpuTimer = setTimeout(() => {}, 60000);
  const pcieTimer = setTimeout(() => {}, 60000);
  const state = {
    gpuDeployTimer: gpuTimer,
    gpuBundleInspectTimer: null,
    pcieTaskTimer: pcieTimer,
    gpuLiveSession: { release: async () => { gpuReleased++; } },
    gpuMode: 'deploying',
    pcieMode: 'assigning',
    pcieProgress: { liveSession: { release: async () => { pcieReleased++; } } },
    pcieSelectedHostIds: ['PCI\\VEN_10DE']
  };
  sharedMod.cleanupVmDeviceSessions(state, (label, fn) => {
    if (label === '' && fn === null) trailingClears++;
  });
  await Promise.resolve();
  assert.equal(gpuReleased, 1);
  assert.equal(pcieReleased, 1);
  assert.equal(trailingClears, 1);
  assert.equal(state.gpuLiveSession, null);
  assert.equal(state.pcieProgress, null);
  assert.equal(state.gpuMode, 'list');
  assert.equal(state.pcieMode, 'list');
  assert.deepEqual(state.pcieSelectedHostIds, []);

  const vmListSrc = fs.readFileSync(path.join(wowScriptsRoot, 'app', 'vm-list.js'), 'utf8');
  assert.ok(vmListSrc.includes('cleanupVmDeviceSessions(appCtx.state, appCtx.setPageTabsTrailingAction)'),
    'vm-list.js must release GPU/PCIe workflow sessions when switching VMs');

  const serverAdapterSrc = readWowDomainSource('server-adapter.js', 'adapter');
  assert.ok(serverAdapterSrc.includes('let telemetryGeneration = 0;'), 'server-adapter.js missing telemetryGeneration counter');
  assert.ok(serverAdapterSrc.includes('gen !== telemetryGeneration'), 'syncTelemetrySubscription must discard superseded WebSocket');
  assert.ok(serverAdapterSrc.includes('adapterState.telemetrySocket !== sock'), 'telemetry WS listeners must reject stale sockets');

  const consoleSrc = readWowDomainSource('ui-design-console.js', 'console');
  assert.ok(consoleSrc.includes('const isMicStillActive = () =>'), 'startSessionMicrophone missing active guard');
  assert.ok(consoleSrc.includes('consoleState.activeVmId !== session.id'), 'startSessionConnecting must guard against inactive tab');
  assert.ok(consoleSrc.includes("const hadPending = Boolean(s.ws || s.connectTimer || s.liveStreamActive || s.connState === 'connecting');"),
    'openTab must close inactive sessions unconditionally including pending resolveLiveConnection');
});

test('G5-3: console-wire.js audio contract matches ConsolePayload Web bounds (8-192 kHz, 1-8ch)', async () => {
  const wire = await import(pathToFileURL(path.join(wowScriptsRoot, 'console-wire.js')).href);
  assert.equal(wire.MIN_AUDIO_SAMPLE_RATE, 8000);
  assert.equal(wire.MAX_AUDIO_SAMPLE_RATE, 192000);
  assert.equal(wire.MIN_AUDIO_CHANNELS, 1);
  assert.equal(wire.MAX_AUDIO_CHANNELS, 8);

  const makeAudioPacket = (sampleRate, channels, format = 1) => {
    const bytesPerSample = format === 1 ? 2 : 4;
    const payloadLen = channels * bytesPerSample;
    const buf = new ArrayBuffer(18 + payloadLen);
    const bytes = new Uint8Array(buf);
    const view = new DataView(buf);
    bytes[0] = 0x45;
    bytes[1] = 0x58;
    bytes[2] = 2;
    bytes[3] = 0;
    bytes[4] = format;
    bytes[5] = channels;
    view.setInt32(6, sampleRate, true);
    view.setBigInt64(10, 1234n, true);
    return bytes;
  };

  assert.ok(wire.parseConsoleBinaryPacket(makeAudioPacket(8000, 1, 1), 2), '8kHz 1ch s16le must parse');
  assert.ok(wire.parseConsoleBinaryPacket(makeAudioPacket(192000, 8, 2), 2), '192kHz 8ch f32le must parse');
  assert.equal(wire.parseConsoleBinaryPacket(makeAudioPacket(7999, 1, 1), 2), null, '<8kHz must be rejected');
  assert.equal(wire.parseConsoleBinaryPacket(makeAudioPacket(192001, 2, 1), 2), null, '>192kHz must be rejected');
  assert.equal(wire.parseConsoleBinaryPacket(makeAudioPacket(384000, 2, 1), 2), null, '384kHz must be rejected');
  assert.equal(wire.parseConsoleBinaryPacket(makeAudioPacket(48000, 9, 1), 2), null, '>8ch must be rejected');

  const sample = new Float32Array([0.1, -0.1]);
  assert.ok(wire.encodeConsoleAudioInputPacket({ sampleRate: 8000, channels: 1, sampleFormat: 0 }, [sample], 8000));
  assert.ok(wire.encodeConsoleAudioInputPacket({ sampleRate: 192000, channels: 8, sampleFormat: 1 }, [sample], 192000));
  assert.equal(wire.encodeConsoleAudioInputPacket({ sampleRate: 7999, channels: 1, sampleFormat: 0 }, [sample], 8000), null);
  assert.equal(wire.encodeConsoleAudioInputPacket({ sampleRate: 192001, channels: 2, sampleFormat: 0 }, [sample], 48000), null);
  assert.equal(wire.encodeConsoleAudioInputPacket({ sampleRate: 48000, channels: 9, sampleFormat: 0 }, [sample], 48000), null);
});

test('G5-4: sync-winonweb.mjs enforces 40-hex pinned commit SHA in release/strict mode while keeping dev flexible', async () => {
  const syncMod = await import(pathToFileURL(path.join(websiteRoot, 'scripts', 'sync-winonweb.mjs')).href);
  const devCfg = syncMod.resolveSyncConfig({}, []);
  assert.equal(devCfg.requirePinnedRef, false);
  assert.equal(devCfg.remoteRef, 'main');

  const pinnedSha = '9fdb7263b7cecffa3d0c2e79a319960ae4a61507';
  const strictCfg = syncMod.resolveSyncConfig({ WINONWEB_REQUIRE_PINNED_REF: '1', WINONWEB_REF: pinnedSha }, []);
  assert.equal(strictCfg.requirePinnedRef, true);
  assert.equal(strictCfg.remoteRef, pinnedSha);

  assert.throws(() => syncMod.resolveSyncConfig({ WINONWEB_REQUIRE_PINNED_REF: '1' }, []), /40-character hex commit SHA/);
  assert.throws(() => syncMod.resolveSyncConfig({ WINONWEB_REQUIRE_PINNED_REF: '1', WINONWEB_REF: 'main' }, []), /40-character hex commit SHA/);
  assert.throws(() => syncMod.resolveSyncConfig({ WINONWEB_REF: '9fdb7263' }, ['--require-pinned-ref']), /40-character hex commit SHA/);
});

test('G5-5: public repository sources contain no private keys, hardcoded tokens, or personal user profile paths', () => {
  const skipDirs = new Set(['bin', 'obj', 'node_modules', 'dist', 'dist-pages', '.astro', '.cache', '.git']);
  const allowedExts = new Set(['.cs', '.js', '.mjs', '.ts', '.astro', '.json', '.yml', '.yaml', '.ps1', '.sh', '.c', '.h', '.cpp', '.mdx', '.md', '.xaml', '.resx']);
  const neutralUsers = new Set(['administrator', 'default', 'public', 'demo', 'user', 'test', 'runner', 'runneradmin', 'containeradministrator']);
  const privateKeyRe = new RegExp('-----BEGIN (?:RSA |EC |OPENSSH |DSA |PGP |PRIVATE )?PRIVATE KEY-----');
  const tokenRe = /\b(?:ghp_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|AKIA[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{35})\b/;
  const userPathRe = /C:[\\/]Users[\\/]([A-Za-z0-9._-]+)[\\/]/gi;
  const localDevToolRe = /(?:\.codex[\\/]worktrees|\.gemini[\\/]antigravity[\\/]brain)/i;
  const violations = [];

  const scanDir = (dir) => {
    if (!fs.existsSync(dir)) return;
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const full = path.join(dir, entry.name);
      if (entry.isDirectory()) {
        if (!skipDirs.has(entry.name)) scanDir(full);
        continue;
      }
      if (!allowedExts.has(path.extname(entry.name).toLowerCase())) continue;
      const rel = path.relative(repoRoot, full).replace(/\\/g, '/');
      if (rel.endsWith('packages.lock.json') || rel.endsWith('packages.trimmed.lock.json')
        || rel === 'website/scripts/test-architecture-gates.mjs'
        || rel === 'src/ExHyperV.Core.Tests/Regression/Core/ArchitectureTests.cs') continue;
      const text = fs.readFileSync(full, 'utf8');
      if (privateKeyRe.test(text)) violations.push(`${rel}: private key header`);
      if (tokenRe.test(text)) violations.push(`${rel}: hardcoded token`);
      if (localDevToolRe.test(text)) violations.push(`${rel}: local agent path`);
      for (const m of text.matchAll(userPathRe)) {
        if (!neutralUsers.has(m[1].toLowerCase())) {
          violations.push(`${rel}: personal user path C:\\Users\\${m[1]}\\`);
        }
      }
    }
  };

  scanDir(path.join(repoRoot, 'src'));
  scanDir(path.join(repoRoot, 'website'));
  scanDir(path.join(repoRoot, '.github'));
  assert.deepEqual(violations, [], `Open-source hygiene violations:\n${violations.join('\n')}`);
});

// Counts are ceilings, not targets. A new script starts at zero.
const innerHtmlLimits = {
  'app/app-settings.js': 2,
  'app/vm-add-events.js': 6,
  'app/vm-add-runner.js': 4,
  'app/vm-add-view.js': 2,
  'app/vm-list.js': 6,
  'app/vm-overview.js': 13,
  'app/vm-settings-console.js': 2,
  'app/vm-settings-core.js': 5,
  'app/vm-settings-extensions.js': 14,
  'app/vm-settings-memory.js': 1,
  'app/vm-settings-processor-affinity.js': 1,
  'app/vm-settings-processor-frequency.js': 1,
  'app/vm-settings-processor-isa.js': 1,
  'app/vm-settings-processor-topology.js': 2,
  'app/vm-settings-processor.js': 2,
  'app/vm-settings-tabs.js': 5,
  'app/vm-summary.js': 9,
  'console/bind-console-events.js': 2,
  'console/display-scale.js': 1,
  'console/flyout-menus.js': 1,
  'console/power-actions.js': 1,
  'console/view-render.js': 11,
  'devices/gpu-deployment.js': 1,
  'devices/gpu-quota.js': 1,
  'devices/gpu-selection.js': 2,
  'devices/gpu.js': 1,
  'devices/network-events.js': 3,
  'devices/network.js': 4,
  'devices/pcie.js': 3,
  'devices/serial.js': 2,
  'devices/storage-add-workbench.js': 9,
  'devices/storage-settings-events.js': 4,
  'devices/storage.js': 3,
  'devices/vtpm.js': 3,
  'fluent-glyph-fallback.js': 1,
  'host-fs-picker.js': 1,
  'host/gpu-engine-picker.js': 1,
  'host/page.js': 6,
  'host/switch-workspace-events.js': 1,
  'remote-page.js': 2,
  'ui-checkpoint-designs.js': 1,
  'ui-design-compute.js': 2
};

// Exact per-module exceptions for composed markup, static icons, and locally
// constrained values. A suffix like "Html" does not make a new value safe.
const reviewedInterpolations = {
  'app/app-settings.js': ['navItemsHtml', 'bodyHtml'],
  'app/vm-add-events.js': ['selected', 'safeName', 'encodeURIComponent(name)'],
  'app/vm-add-view.js': ['basicBody'],
  'app/vm-list.js': ['filesSectionHtml'],
  'app/vm-overview.js': [
    'screenCardHtml', 'railHtml', 'pct', 'idx', 'dt.glyph', 'selectors', 'bodyHtml', 'diskCards',
    'netCards', 'safeMac', 'ipv4Html', 'ipv6Html', 'renderTcDetailCardHtml(...)', 'createUsageChartHtml(...)'
  ],
  'app/vm-settings-console.js': ['externalDisabledAttrs', 'generalBodyHtml', 'enhancedBodyHtml', 'basicBodyHtml'],
  'app/vm-settings-core.js': ['renderNpuNavigationIconSvg()', 'item.glyph', 'dividerHtml', 'iconHtml'],
  'app/vm-settings-extensions.js': ['glyph', 'usbGlyph(item)', "fields.map(appCtx.renderTitleFirstKvItemHtml).join('')"],
  'app/vm-settings-memory.js': ['sgxInfoBannerHtml', 'bodyGridHtml'],
  'app/vm-settings-processor-affinity.js': ['hybridQuickHtml', "tiles.join('')"],
  'app/vm-settings-processor-frequency.js': [
    'modeLabel', 'eppRatio', 'eppPos', 'eppLock.disabled', 'formatEppLabel(eppPos)',
    'renderFreqSliderCard(...)', 'renderStepperCard(winF)', 'appCtx.renderSettingLabelHtml(...)'
  ],
  'app/vm-settings-processor-isa.js': ['gridBodyHtml'],
  'app/vm-settings-processor-topology.js': [
    'smtLabel', 'smtPills', 'socketLabel', 'numaLabel', 'l3CountLabel', 'clusterLabel', 'l3DistLabel',
    'distPills', 'l3WaysLabel', 'cur.socketCount', 'cur.numaCount', 'cur.l3PerNode', 'cur.clustersPerSocket',
    'cur.l3Ways', 'vcpu', 'getStageClass()', 'renderTopoSliderHtml(...)', 'renderSocketsDiagramHtml()'
  ],
  'app/vm-settings-processor.js': ['buildTopologyPreviewHtml()', 'cardsHtml'],
  'app/vm-settings-tabs.js': ['itemsHtml', 'cardsHtml', 'sbColsCls', 'sbPillsHtml', 'appCtx.renderSettingLabelHtml(...)'],
  'app/vm-summary.js': ['selected', 'safeName', 'encodeURIComponent(name)', 'tab.glyph', 'tab.rotate', 'iconHtml'],
  'console/flyout-menus.js': ['osPath', 'popBtnHtml'],
  'devices/gpu-deployment.js': ['completionBoxHtml', 'taskListHtml', 'fallbackDecisionHtml'],
  'devices/gpu-quota.js': ['renderGpuIconBadgeHtml(...)', 'statusBannerHtml', 'renderGpuQuotaFieldsHtml(...)'],
  'devices/gpu-selection.js': ['hostRowsHtml'],
  'devices/gpu.js': ['renderAddGpuRowCardHtml(...)', 'cardsHtml'],
  'devices/network.js': ['renderNicOneScreenConvergedEditorHtml(...)', 'renderNicAddRowCardHtml(...)', 'cardsHtml'],
  'devices/pcie.js': ['rowsHtml', 'poolCardsHtml', 'addRowHtml(false)', 'cardsHtml'],
  'devices/serial.js': ['lockBannerHtml', 'cardsHtml', 'renderSettingLabelHtml(...)'],
  'devices/storage.js': ['unresolvedBannerHtml', 'rowsHtml', 'errBannerHtml', 'renderStorageAddRowCardHtml(...)', 'cardsHtml'],
  'devices/vtpm.js': [
    'bodyHtml', 'busyBarHtml', 'settingsTabsHtml', 'settingsBodyHtml', 'lockBannerHtml', 'subtitleHtml',
    'isTpmEnabled', 'inlineDisableConfirmHtml', 'renderTitleFirstKvItemHtml(...)', 'buildVtpmInfobarHtml(...)'
  ],
  'fluent-glyph-fallback.js': ['pathData'],
  'host-fs-picker.js': ['listHtml'],
  'host/page.js': [
    'tabsHtml', 'renderBodyByActiveTab()', 'buildHostNoticeHtml()', 'tipHeadCls', 'tipRightHtml',
    'rowsHtml', 'headHtml', 'leftMeta', 'rightMeta', 'toneColor'
  ],
  'host/switch-workspace-events.js': ['dirtyDot', 'getSwitchModeToneClass(sw)', 'sw.endpoints.length'],
  'remote-page.js': ['infoBtnHtml(modeDesc)', 'configCardHtml', 'serverInfoCardHtml'],
  'ui-checkpoint-designs.js': [
    'width', 'height', 'panX', 'panY', 'zoom', 'pathsSvg', 'nodesHtml', 'renameBarHtml', 'emptyStateHtml',
    'flyoutHtml', 'pendingBannerHtml', 'confirmDialogHtml', 'recheckDialogHtml'
  ]
};

const safeHtmlCalls = new Set([
  'escapeHtml', 'esc', 'escapeDeviceHtml', 'escapeCpHtml', 'appCtx.escapeHtmlText', 'context.viewRender.escapeHtml',
  'Number', 'Boolean'
]);

function* jsNodes(node, type) {
  if (!node?.type) return;
  if (node.type === type) yield node;
  for (const child of Object.values(node)) {
    if (Array.isArray(child)) {
      for (const item of child) yield* jsNodes(item, type);
    } else if (child?.type) yield* jsNodes(child, type);
  }
}

function inspectInnerHtml(raw, file) {
  // Parse the original so regex literals and nested templates keep their JS meaning.
  // The comment-stripped text preserves source offsets for exact expression comparisons.
  const tree = parse(raw, { sourceType: 'module', attachComment: false });
  const stripped = stripJsComments(raw);
  const text = node => stripped.slice(node.start, node.end).trim();
  const reviewed = reviewedInterpolations[file] ?? [];
  const unsafe = [];
  let count = 0;

  function safe(node) {
    if (['StringLiteral', 'NumericLiteral', 'BooleanLiteral'].includes(node.type)) return true;
    if (node.type === 'TemplateLiteral') return true; // Its interpolations are visited separately below.
    if (node.type === 'ConditionalExpression') return safe(node.consequent) && safe(node.alternate);
    if (node.type === 'UnaryExpression') return node.operator === '!';
    if (node.type === 'BinaryExpression') return ['===', '!==', '<', '>', '<=', '>='].includes(node.operator);
    if (reviewed.includes(text(node))) return true;
    if (node.type !== 'CallExpression') return false;
    const callee = text(node.callee);
    const args = node.arguments;
    if (safeHtmlCalls.has(callee) || reviewed.includes(callee + '(...)')) return true;
    if (callee === 't' || callee === 'tf') {
      return args[0]?.type === 'StringLiteral' && args.slice(1).every(safe);
    }
    if (node.callee.type !== 'MemberExpression' || node.callee.computed) return false;
    if (node.callee.property.name === 'toFixed') return args.every(arg => arg.type === 'NumericLiteral');
    // Only join the group menu's template rows. Every nested value still goes through safe().
    const rows = node.callee.object;
    return file === 'app/vm-list.js' && node.callee.property.name === 'join'
      && args.length === 1 && args[0].value === '' && rows.type === 'CallExpression'
      && text(rows.callee) === 'vmGroupsState.map' && rows.arguments.length === 1
      && rows.arguments[0].type === 'ArrowFunctionExpression' && rows.arguments[0].body.type === 'TemplateLiteral';
  }

  for (const { left, operator, right } of jsNodes(tree, 'AssignmentExpression')) {
    if (!['=', '+='].includes(operator) || left.type !== 'MemberExpression') continue;
    if ((left.computed ? left.property.value : left.property.name) !== 'innerHTML') continue;
    count++;
    for (const template of jsNodes(right, 'TemplateLiteral')) {
      for (const expr of template.expressions) {
        if (!safe(expr)) unsafe.push(`${file}:${expr.loc.start.line} unreviewed innerHTML interpolation: ${text(expr)}`);
      }
    }
  }
  return { count, unsafe };
}

test('G5-6: WoW innerHTML assignments stay within file limits and template interpolations are safe', () => {
  const issues = [];
  const files = walkFiles(wowScriptsRoot, file => file.endsWith('.js'));
  assert.ok(files.length > 0);
  for (const file of files) {
    const rel = path.relative(wowScriptsRoot, file).replaceAll('\\', '/');
    const { count, unsafe } = inspectInnerHtml(fs.readFileSync(file, 'utf8'), rel);
    const limit = innerHtmlLimits[rel] ?? 0;
    if (count > limit) issues.push(`${rel}: ${count} innerHTML assignments exceed limit ${limit}`);
    issues.push(...unsafe);
  }
  assert.deepEqual(issues, [], issues.join('\n'));
});

test('G5-6: innerHTML inspection covers nested templates, conditionals and compound writes', () => {
  const sample = [
    '// el.innerHTML = ignored',
    'const example = "el.innerHTML = ignored"',
    'el.innerHTML === other',
    'el.innerHTML = `<p>${escapeHtml(row.name)} ${Number(row.count)}</p>`',
    'el.innerHTML += rows.map(row => `<p>${ok ? `<b>${row.name}</b>` : ""}</p>`).join("")',
    'el.innerHTML /* update */ = `${esc(first) + second} ${t(dynamic)} ${unknownHtml}`'
  ].join(';\n');
  const { count, unsafe } = inspectInnerHtml(sample, 'new.js');
  assert.equal(count, 3);
  assert.equal(unsafe.length, 4);
});
