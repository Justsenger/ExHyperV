
import assert from 'node:assert/strict';
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { pathToFileURL } from 'node:url';
import { test } from 'node:test';
import { CORE_EN_DICT, WOW_CORE_METADATA, WOW_ZH_LANGUAGE_AUTONYM } from '../scripts/i18n-core.g.js';
import { EN_DICT, WOW_ONLY_EN_DICT } from '../scripts/i18n-en.js';

const scripts = new URL('../scripts/', import.meta.url);
const core = new URL('../../ExHyperV.Core/Contracts/', import.meta.url);
const api = JSON.parse(readFileSync(new URL('API.json', core), 'utf8'));
const catalog = JSON.parse(readFileSync(new URL('catalog.json', core), 'utf8'));
const members = new Map(api.types.flatMap(type => [[type.uid, type], ...type.members.map(member => [member.uid, member])]));

const sources = readdirSync(scripts, { recursive: true, withFileTypes: true })
  .filter(entry => entry.isFile() && entry.name.endsWith('.js'))
  .map(entry => {
    const url = pathToFileURL(join(entry.parentPath, entry.name));
    return { url, path: url.pathname, source: readFileSync(url, 'utf8') };
  });

/** Read a delimited list while skipping nested expressions and quoted text. */
function splitParts(text, start, closer, signature = false) {
  const openings = { '(': ')', '[': ']', '{': '}' };
  if (signature) openings['<'] = '>';
  const parts = [];
  const stack = [closer];
  let from = start;
  for (let i = start; i < text.length; i++) {
    const ch = text[i];
    if (ch === '"' || ch === "'" || ch === '\x60') {
      const quote = ch;
      while (++i < text.length && text[i] !== quote) {
        if (text[i] === '\\') i++;
      }
    } else if (!signature && text.startsWith('//', i)) {
      const end = text.indexOf('\n', i);
      i = end < 0 ? text.length : end;
    } else if (!signature && text.startsWith('/*', i)) {
      const end = text.indexOf('*/', i + 2);
      i = end < 0 ? text.length : end + 1;
    } else if (openings[ch]) {
      stack.push(openings[ch]);
    } else if (ch === stack.at(-1)) {
      stack.pop();
      if (stack.length === 0) {
        const final = text.slice(from, i).trim();
        if (final) parts.push(final);
        return parts;
      }
    } else if (ch === ',' && stack.length === 1) {
      parts.push(text.slice(from, i).trim());
      from = i + 1;
    }
  }
  assert.fail('Unclosed list at ' + text.slice(start - 1, start + 100));
}

function parameterNames({ name, signature }) {
  const methodName = signature.lastIndexOf(' ' + name + '(');
  const opening = methodName < 0 ? -1 : methodName + name.length + 1;
  if (opening < 0) return [];
  return splitParts(signature, opening + 1, ')', true).map(parameter => {
    const declaration = parameter.split('=')[0].trim();
    const name = declaration.match(/\b(\w+)$/)?.[1];
    assert.ok(name, parameter);
    return { name, optional: declaration !== parameter || /\bCancellationToken\b/.test(declaration) };
  });
}

test('every WoW Core API UID exists in API and catalog', () => {
  const found = new Set();
  for (const { path, source } of sources) {
    for (const match of source.matchAll(/(['"\x60])([MPFTC]:[A-Za-z_][^\s'"\x60]+)\1/g)) {
      const uid = match[2];
      found.add(uid);
      assert.ok(members.has(uid), path + ' references an unknown Core API UID ' + uid);
      assert.ok(uid.startsWith('T:') ? Object.hasOwn(catalog.types, uid.slice(2)) : Object.hasOwn(catalog.members, uid),
        path + ' references an uncatalogued Core API UID ' + uid);
    }
  }
  assert.ok(found.size > 150, 'Expected to cover the Core API references across WoW');
});

test('Core calls pass declared argument names and include required arguments', () => {
  let checked = 0;
  for (const { path, source } of sources) {
    const invocations = /\b(client\.(?:call|retainService)|safeCall|callWithVm(?:Query|Gpu)Handle|runTrackedSessionCall)\(\s*(['"])([MC]:[^\s'"]+)\2\s*(,|\))/g;
    for (const match of source.matchAll(invocations)) {
      const [, , , uid, separator] = match;
      const member = members.get(uid);
      assert.ok(member, uid);
      let args = [];
      if (separator === ',') {
        const index = match.index + match[0].length;
        const start = index + source.slice(index).match(/^\s*/)[0].length;
        if (source[start] === '{') {
          args = splitParts(source, start + 1, '}');
        } else {
          const argName = source.slice(start).match(/^(\w+)\s*[,)]/)?.[1];
          assert.ok(argName, path + ' cannot inspect arguments for ' + uid);
          const declaration = new RegExp('\\bconst\\s+' + argName + '\\s*=\\s*\\{', 'g');
          const bindings = [...source.slice(0, match.index).matchAll(declaration)];
          assert.equal(bindings.length, 1, path + ' must have one inspectable binding for ' + uid);
          const binding = bindings[0];
          args = splitParts(source, binding.index + binding[0].length, '}');
        }
      }
      const parameters = parameterNames(member);
      const accepted = new Set(parameters.map(parameter => parameter.name));
      const names = new Set(args.map(argument => {
        const key = argument.match(/^(?:['"]([\w$]+)['"]|([\w$]+))\s*(?::|$)/);
        assert.ok(key, path + ' cannot inspect argument ' + argument + ' for ' + uid);
        return key[1] || key[2];
      }));
      assert.equal(names.size, args.length, path + ' passes duplicate argument names to ' + uid);
      for (const name of names) assert.ok(accepted.has(name), path + ' passes unknown argument ' + name + ' to ' + uid);
      for (const parameter of parameters) {
        if (!parameter.optional) assert.ok(names.has(parameter.name), path + ' omits ' + parameter.name + ' for ' + uid);
      }
      checked++;
    }
  }
  assert.ok(checked > 120, 'Expected to cover the adapter Core call sites');
});

test('facades expose the supported symbols without browser globals', async () => {
  assert.equal(typeof globalThis.document, 'undefined');
  assert.equal(typeof globalThis.window, 'undefined');
  const adapter = await import('../scripts/server-adapter.js');
  const console = await import('../scripts/ui-design-console.js');
  assert.deepEqual(Object.keys(adapter).sort(), [
    'applyNetworkReading', 'createServerAdapter', 'formatBitRate', 'formatBytesBinary',
    'formatBytesCompact', 'formatRateBytes', 'formatTimespanText', 'mapHostInterface',
    'requestConsoleConnection', 'resolveDiskNumberForPath', 'resolveOsDisplay'
  ]);
  assert.deepEqual(Object.keys(console).sort(), [
    'canReceiveGuestClipboard', 'createConsoleController', 'hasSessionFrame',
    'isSessionDisplayReady', 'isSessionLiveMode', 'resetSessionStreamState'
  ]);
  for (const value of [...Object.values(adapter), ...Object.values(console)]) assert.equal(typeof value, 'function');
});

test('runtime modules fit the line budget and use local browser ESM paths', () => {
  assert.ok(sources.length > 60);
  for (const { url, path, source } of sources) {
    const lineCount = source === '' ? 0 : source.replace(/(?:\r\n|\r|\n)$/, '').split(/\r\n|\r|\n/).length;
    assert.ok(lineCount <= 1500, `${path} has ${lineCount} lines and a limit of 1500`);
    assert.doesNotMatch(source, /@ts-nocheck/);
    const specifiers = /(?:^\s*(?:import|export)\s+[^'"()\n]*(?:\{[^}]*\}\s*)?\s*from\s+|^\s*import\s+|\bimport\(\s*)['"]([^'"]+)['"]/gm;
    for (const [, specifier] of source.replace(/\/\*\*[\s\S]*?\*\//g, '').matchAll(specifiers)) {
      assert.match(specifier, /^\.\.?\/.+\.js$/, path + ' must use a relative browser module URL');
      const target = new URL(specifier, url);
      assert.ok(statSync(target).isFile(), path + ' references a missing file ' + specifier);
    }
  }
});

test('WoW serves the shared and exclusive translations without collisions', () => {
  for (const value of [CORE_EN_DICT, WOW_CORE_METADATA, WOW_ONLY_EN_DICT, EN_DICT]) {
    assert.ok(Object.isFrozen(value));
  }
  const coreKeys = Object.keys(CORE_EN_DICT);
  assert.equal(coreKeys.length, WOW_CORE_METADATA.coreDictCount);
  assert.deepEqual(coreKeys, [...coreKeys].sort());
  assert.deepEqual(Object.keys(WOW_ONLY_EN_DICT).filter(key => Object.hasOwn(CORE_EN_DICT, key)), []);
  assert.deepEqual(EN_DICT, {
    ...CORE_EN_DICT,
    ...WOW_ONLY_EN_DICT,
    [WOW_ZH_LANGUAGE_AUTONYM]: WOW_ZH_LANGUAGE_AUTONYM
  });
});

