import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { mkdir, mkdtemp, readdir, readFile, rm, writeFile } from 'node:fs/promises';
import os from 'node:os';
import path from 'node:path';
import test from 'node:test';
import { fileURLToPath } from 'node:url';
import { installBundle, validateBundle } from './core-api.mjs';

const contractsPath = 'src/ExHyperV.Core/Contracts';
const skippedDirectories = new Set(['bin', 'obj', 'external', 'External', '.git', '.artifacts', '.cache']);
const sourceExtensions = new Set([
  '.cs', '.ps1', '.csproj', '.props', '.targets', '.resx', '.xml', '.json',
  '.html', '.css', '.md', '.mjs', '.woff2', '.txt',
]);
const generatedContracts = new Set(['FieldHelp.json', 'API.md', 'API.json'].map(name => contractsPath + '/' + name));

async function computeCoreSourceSha256(repoRoot) {
  const files = [];
  async function visit(relativeDirectory) {
    const entries = await readdir(path.join(repoRoot, relativeDirectory), { withFileTypes: true });
    for (const entry of entries) {
      const relative = relativeDirectory + '/' + entry.name;
      if (entry.isDirectory()) {
        if (!skippedDirectories.has(entry.name) && relative.toLowerCase() !== (contractsPath + '/Fixtures').toLowerCase()) {
          await visit(relative);
        }
      } else if (sourceExtensions.has(path.extname(entry.name).toLowerCase()) && !generatedContracts.has(relative)) {
        files.push(relative);
      }
    }
  }
  await visit('src/ExHyperV.Core');
  await visit('website/src/api');
  files.sort((a, b) => a < b ? -1 : a > b ? 1 : 0);

  const hash = createHash('sha256');
  for (const relative of files) {
    let content = await readFile(path.join(repoRoot, relative));
    if (path.extname(relative) !== '.woff2') {
      let text = content.toString('utf8').replace(/^\uFEFF/, '').replaceAll('\r\n', '\n');
      if (relative === contractsPath + '/guide.md') {
        text = text.replace(/<!-- api-(reference|examples|example-[\w-]+):start -->.*?<!-- api-\1:end -->/gs, '');
      }
      content = Buffer.from(text, 'utf8');
    }
    hash.update(relative + '\0' + content.length + '\0');
    hash.update(content);
  }
  return hash.digest('hex');
}

async function readCoreContractDigests(repoRoot) {
  const directory = path.join(repoRoot, contractsPath);
  const [markdown, json] = await Promise.all([
    readFile(path.join(directory, 'API.md'), 'utf8'),
    readFile(path.join(directory, 'API.json'), 'utf8'),
  ]);
  return {
    'API.md': markdown.match(/<!-- source-sha256: ([a-f0-9]{64}) -->/i)?.[1],
    'API.json': JSON.parse(json).source?.contentSha256,
  };
}

test('checked-in Core API contracts match the current source digest', async () => {
  const repoRoot = fileURLToPath(new URL('../../', import.meta.url));
  const digest = await computeCoreSourceSha256(repoRoot);
  assert.deepEqual(await readCoreContractDigests(repoRoot), { 'API.md': digest, 'API.json': digest });
});

test('changing a Core project input makes both stored API digests stale', async t => {
  const repoRoot = await mkdtemp(path.join(os.tmpdir(), 'exhyperv-api-source-test-'));
  t.after(() => rm(repoRoot, { recursive: true, force: true }));
  const directory = path.join(repoRoot, contractsPath);
  const websiteApi = path.join(repoRoot, 'website/src/api');
  await mkdir(directory, { recursive: true });
  await mkdir(websiteApi, { recursive: true });
  await writeFile(path.join(websiteApi, 'index.html'), '<html></html>\n');

  const project = path.join(repoRoot, 'src/ExHyperV.Core/ExHyperV.Core.csproj');
  const projectContent = '<Project><PropertyGroup><Version>1.0.0</Version></PropertyGroup></Project>\r\n';
  await writeFile(project, projectContent);

  async function writeContractDigests(digest) {
    await writeFile(path.join(directory, 'API.md'), '<!-- source-sha256: ' + digest + ' -->\n');
    await writeFile(path.join(directory, 'API.json'), JSON.stringify({ source: { contentSha256: digest } }));
  }
  await writeContractDigests('0'.repeat(64));
  const initial = await computeCoreSourceSha256(repoRoot);
  await writeContractDigests(initial);
  assert.deepEqual(await readCoreContractDigests(repoRoot), { 'API.md': initial, 'API.json': initial });
  assert.equal(await computeCoreSourceSha256(repoRoot), initial);

  await writeFile(project, projectContent.replace('1.0.0', '1.0.1'));
  const updated = await computeCoreSourceSha256(repoRoot);
  const stale = await readCoreContractDigests(repoRoot);
  assert.notEqual(stale['API.md'], updated);
  assert.notEqual(stale['API.json'], updated);

  await writeContractDigests(updated);
  assert.deepEqual(await readCoreContractDigests(repoRoot), { 'API.md': updated, 'API.json': updated });
  assert.equal(await computeCoreSourceSha256(repoRoot), updated);
});

function fixture({ dirty = false, branch = '2.0.0', version = '2.0.0-Alpha' } = {}) {
  const data = { schemaVersion: 1, source: { contentSha256: 'b'.repeat(64) }, version, types: [{ members: [{ name: 'QueryAsync' }] }] };
  const bundle = {
    'index.html': Buffer.from(`<!doctype html><html><script type="application/json" id="api-data">${JSON.stringify(data)}</script></html>`),
    'API.json': Buffer.from(JSON.stringify(data)),
    'API.md': Buffer.from('# ExHyperV.Core API\n'),
  };
  const files = Object.fromEntries(Object.entries(bundle).map(([name, bytes]) => [name, { bytes: bytes.length, sha256: createHash('sha256').update(bytes).digest('hex') }]));
  bundle['manifest.json'] = Buffer.from(JSON.stringify({ schemaVersion: 1, source: { repository: 'Justsenger/ExHyperV', branch, revision: 'a'.repeat(40), dirty }, generatedAt: '2026-11-02T00:00:00Z', version, types: 1, members: 1, files }));
  return bundle;
}

test('production rejects uncommitted content but allows feature branches and detached checkouts', () => {
  for (const branch of ['2.0.0', 'codex/website', '']) assert.equal(validateBundle(fixture({ branch })).types, 1);
  assert.throws(() => validateBundle(fixture({ dirty: true })), /Uncommitted/);
  assert.equal(validateBundle(fixture({ dirty: true }), { allowDirty: true }).source.dirty, true);
});

test('a partial or mixed export cannot replace the last valid documentation', async () => {
  const temporary = await mkdtemp(path.join(os.tmpdir(), 'exhyperv-api-test-'));
  const destination = path.join(temporary, 'api');
  try {
    const original = fixture();
    await installBundle(original, destination);
    const broken = fixture({ version: '2.0.1-Alpha' });
    broken['index.html'] = original['index.html'];
    await assert.rejects(installBundle(broken, destination), /checksum mismatch/);
    assert.deepEqual(await readFile(path.join(destination, 'index.html')), original['index.html']);
    const missing = fixture();
    delete missing['API.md'];
    await assert.rejects(installBundle(missing, destination), /Empty API file/);
    const next = fixture({ version: '2.0.2-Alpha' });
    await installBundle(next, destination);
    assert.deepEqual(await readFile(path.join(destination, 'index.html')), next['index.html']);
  } finally { await rm(temporary, { recursive: true, force: true }); }
});

test('a bundle from another repository is rejected', () => {
  const bundle = fixture();
  const manifest = JSON.parse(bundle['manifest.json']);
  manifest.source.repository = 'another/repository';
  bundle['manifest.json'] = Buffer.from(JSON.stringify(manifest));
  assert.throws(() => validateBundle(bundle), /Unexpected Core/);
});
