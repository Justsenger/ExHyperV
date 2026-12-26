// Exercise the published executable over stdio using the website's actual wire payloads.
import assert from 'node:assert/strict';
import {checkGuide} from './guide-examples.mjs';
import { execFileSync, spawn, spawnSync } from 'node:child_process';
import { once } from 'node:events';
import { mkdir, mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:http';
import { tmpdir } from 'node:os';
import { join, resolve } from 'node:path';
import { createInterface } from 'node:readline';
import { createHash, randomUUID } from 'node:crypto';

const [executable, catalogDir, previousExe, labVmId] = process.argv.slice(2);
assert(executable, 'Usage: node check-package.mjs <exe> [built-api-directory] [previous-exe]');
const reference = process.env.EXHYPERV_TEST_MCP_REFERENCE;
const local = (...args) => spawnSync(resolve(executable), args, { encoding: 'utf8', timeout: 90000 });
const config = JSON.parse(local('--print-config').stdout);
assert.equal(config.mcpServers.exhyperv.command.toLowerCase(), resolve(executable).toLowerCase());
assert.deepEqual(config.mcpServers.exhyperv.args, ['--access', 'read']);
const custom = ['--access','read','--profile', 'vm-manage', '--vm-allowlist', 'Lab 试验'];
assert.deepEqual(JSON.parse(local('--print-config', ...custom).stdout).mcpServers.exhyperv.args, custom);
assert.equal(local('--print-config', '--transport', 'http').status, 2);
const doctor = local('--doctor');
assert([0, 1].includes(doctor.status), doctor.stderr);
const report = JSON.parse(doctor.stdout);
assert.deepEqual(report.config, config);
assert.equal(report.contractReviewed, true);
const readOnlyReport = JSON.parse(local('--doctor', '--access','read').stdout);
assert.deepEqual(readOnlyReport.tools, report.tools);
assert.equal(readOnlyReport.access, 'read');
assert.equal(readOnlyReport.readOnly, true);
for (const retired of ['compact','daily','guided','lite','vm-ops'])
  assert.equal(local('--print-config','--profile',retired).status,2);
const management = JSON.parse(local('--doctor','--profile','vm-manage','--loading','all').stdout);
assert.equal(management.profile, 'vm-manage');
assert(management.tools.includes('vm_query') && !management.tools.some(n=>n.startsWith('console_')));
assert(report.tools.includes('capability_search') && report.tools.includes('capability_query'));
assert(!report.tools.includes('capability_execute'));
assert(report.tools.includes('vm_inspect') && !report.tools.includes('vm_resize'));
const guide=await checkGuide(resolve(executable),report);
console.log(JSON.stringify({...report,guide}));
if (reference) {
  const loadCatalog = exe => {
    const catalog = JSON.parse(execFileSync(resolve(exe), ['--api-catalog'], { maxBuffer: 128 * 1024 * 1024 }));
    delete catalog.coverage.coreModuleId; // Assigned per module build.
    return catalog;
  };
  const actual = loadCatalog(executable);
  const expected = loadCatalog(reference);
  assert.equal(actual.entries.length, expected.entries.length);
  for (const [index, entry] of actual.entries.entries())
    assert.deepEqual(entry, expected.entries[index], entry.apiId);
  assert.deepEqual({ ...actual, entries: undefined }, { ...expected, entries: undefined });
  console.log(JSON.stringify({ types: actual.types, members: actual.members }));
}
const documents = new Map();
if (catalogDir) {
  const load = async id => JSON.parse(await readFile(join(catalogDir, id + '.json'), 'utf8'));
  const index = await load('index');
  documents.set('index', index);
  for (const category of index.categories) documents.set(category.id, await load(category.id));
} else {
  const { buildOsApiIndex, buildOsCategoryPayload } = await import('../../../website/src/data/os-api.js');
  const index = buildOsApiIndex();
  documents.set('index', index);
  for (const category of index.categories) documents.set(category.id, buildOsCategoryPayload(category.id));
}
const payloads = new Map([...documents].map(([id, data]) => ['/api/os/' + id + '.json', JSON.stringify(data)]));
const server = createServer((req, res) => {
  const json = payloads.get(req.url);
  res.writeHead(json ? 200 : 404, { 'content-type': 'application/json' });
  res.end(json);
});
const state = await mkdtemp(join(tmpdir(), 'exhyperv-mcp-check-'));
const missingId = randomUUID();
const identity = execFileSync('whoami.exe', ['/user', '/fo', 'csv', '/nh'], { encoding: 'utf8' });
const userSid = identity.match(/S-1-[0-9-]+/i)[0];
execFileSync('icacls.exe', [state, '/inheritance:r', '/grant:r',
  '*' + userSid + ':(OI)(CI)F', '*S-1-5-18:(OI)(CI)F', '*S-1-5-32-544:(OI)(CI)F']);
const receiptId = createHash('sha256').update('package-test').digest('hex');
const requests = join(state, 'requests');
await mkdir(requests);
await writeFile(join(requests, receiptId + '.json'), JSON.stringify({
  Id: receiptId, Fingerprint: 'fixture', Tool: 'vm_checkpoint_create', State: 'Completed',
  StartedAt: new Date().toISOString(), EndedAt: new Date().toISOString()
}));
server.listen(0, '127.0.0.1');
await once(server, 'listening');

async function check(exe, catalog, labPhase, snapshot) {
  const vmId = labVmId;
  const options = snapshot?.options ?? (snapshot ? ['--profile', snapshot.profile, '--access','manage','--loading','all'] : labPhase ? ['--profile', 'full', '--access','manage','--loading','all','--vm-allowlist', vmId] : ['--profile', 'full', '--access','read','--loading','all']);
  const childState = snapshot?.probe ? await mkdtemp(join(state, 'tool-probe-')) : state;
  const child = spawn(resolve(exe), [...options, '--lang', snapshot?.language ?? 'en'], {
    env: { ...process.env, EXHYPERV_MCP_STATE_DIRECTORY: childState,
      EXHYPERV_OS_CATALOG_BASE_URL: 'http://127.0.0.1:' + server.address().port },
    stdio: ['pipe', 'pipe', 'inherit']
  });
  const exited = once(child, 'exit');
  const lines = createInterface({ input: child.stdout })[Symbol.asyncIterator]();
  let sequence = 0;
  async function rpc(method, params) {
    const id = ++sequence;
    const timeout = setTimeout(() => child.kill(), 30000);
    try {
      child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id, method, params }) + '\n');
      while (true) {
        const { done, value } = await lines.next();
        assert(!done, 'MCP exited during ' + method);
        const reply = JSON.parse(value);
        if (reply.id !== id) continue;
        assert(!reply.error, JSON.stringify(reply.error));
        return reply.result;
      }
    } finally { clearTimeout(timeout); }
  }
  async function probe(candidates, routes) {
    const outcomes = {};
    if (snapshot.probe) {
      for (const tool of candidates) {
        // Exercise backend lookups with private, nonexistent IDs. Never create a VM in the profile sweep.
        if (!tool.inputSchema.required?.length)
          assert(tool.annotations?.readOnlyHint === true ||
            ['server_requests', 'core_operations', 'core_objects', 'console_sessions', 'console_record', 'guest_credential_remove'].includes(tool.name),
            'Review parameterless tool before invoking it: ' + tool.name);
        const args = {};
        if (tool.name === 'console_record') {
          args.sessionId = missingId;
          args.background = false;
        } else if (tool.name === 'guest_credential_remove') {
          args.credentialRef = 'missing-' + missingId;
        } else if (tool.name === 'guest_credential_set') {
          args.credentialRef = 'probe-' + missingId;
        }
        for (const key of tool.inputSchema.required ?? []) {
          const property = tool.inputSchema.properties[key];
          const type = Array.isArray(property.type) ? property.type.find(t => t !== 'null') : property.type;
          if (key === 'parameters' && tool.name === 'vm_create') continue;
          if (key === 'bundlePath') args[key] = join(state, 'missing.zip');
          else if (key === 'base64') args[key] = 'AQID';
          else args[key] = property.enum?.[0] ?? ({ array: [], object: {}, boolean: false, integer: 1, number: 1 })[type] ?? missingId;
        }
        const name = routes?.get(tool.name) ?? tool.name;
        const reply = await rpc('tools/call', { name, arguments: name === tool.name ? args : {tool:tool.name,arguments:args} });
        if(name==='capability_execute' && !tool.inputSchema.properties.arguments && tool.inputSchema.required?.length) {
          // Probe only requests already rejected for the private missing target.
          if(reply.isError) {
            const flat=await rpc('tools/call',{name,arguments:{tool:tool.name,...args}});
            assert.equal(flat.isError,true,tool.name);
            assert.equal(flat.structuredContent?.error?.diagnosticCode,reply.structuredContent?.error?.diagnosticCode,tool.name);
          }
        }
        const envelope = reply.structuredContent;
        outcomes[tool.name] = {
          error: reply.isError === true,
          success: envelope?.success,
          diagnostic: envelope?.error?.diagnosticCode,
          fields: Object.keys(envelope?.data ?? {}).filter(key => !/^\d+$/.test(key)).sort(),
          content: reply.content.map(item => item.type)
        };
      }
    }
    return outcomes;
  }
  async function call(name, args) {
    const result = await rpc('tools/call', { name, arguments: args });
    // Older clients consume the text envelope.
    const reply = JSON.parse(result.content[0].text);
    assert(reply.success, JSON.stringify({ name, args, error: reply.error }));
    return reply.data;
  }
  try {
    const hello = await rpc('initialize', { protocolVersion: '2025-03-26', capabilities: {},
      clientInfo: { name: 'catalog-contract', version: '1' } });
    assert.equal(hello.protocolVersion, '2025-03-26');
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
    let listing = await rpc('tools/list', {});
    const tools = [...listing.tools];
    while (listing.nextCursor) {
      listing = await rpc('tools/list', { cursor: listing.nextCursor });
      tools.push(...listing.tools);
    }
    if (snapshot?.options) {
      if (!snapshot.access) return tools;
      const native = new Map(snapshot.native.map(t => [t.name, t]));
      const names = new Set(tools.map(t => t.name));
      assert.equal(names.has('capability_execute'), snapshot.access === 'manage');
      // The SDK omits the prompts capability entirely when no workflows are authorized.
      assert.equal(Boolean(hello.capabilities.prompts), snapshot.access === 'manage');
      const prompts = hello.capabilities.prompts ? (await rpc('prompts/list', {})).prompts : [];
      assert.deepEqual(prompts.map(p=>p.name).sort(), snapshot.access === 'read' ? [] :
        ['computer_use_workflow','gpu_pv_setup','safe_system_change','serial_troubleshoot']);
      for (const p of prompts) {
        const args = Object.fromEntries((p.arguments ?? []).map(a=>[a.name, 'test']));
        const prompt = await rpc('prompts/get', {name:p.name, arguments:args});
        const text = prompt.messages[0].content.text;
        assert(text.includes('capability_search') && text.includes('via') && text.includes('test'), p.name);
        for(const ref of text.match(/\b(?:vm|console|gpu|host|core|server|os)_[a-z0-9_]+\b/g) ?? [])
          assert(native.has(ref), p.name + ' uses disabled ' + ref);
      }
      const lookup = async query => (await call('capability_search', {group:'api',query})).page.entries;
      const processors = (await lookup('GetVmProcessorAsync')).filter(m=>m.name==='GetVmProcessorAsync');
      assert.equal(processors.length, snapshot.access === 'manage' ? 2 : 1);
      for (const method of processors) {
        if (method.apiId.endsWith('(System.Guid)')) {
          assert.equal(method.recommendedTool,'vm_processor_get');
          assert.equal(method.via,'vm_processor_get');
          assert(method.inputSchema.properties.vmId);
        } else {
          assert.equal(method.recommendedTool, undefined);
          assert.equal(method.via,'capability_execute');
        }
      }
      if (snapshot.access === 'manage') {
        const power = (await lookup('ExecuteControlActionAsync')).filter(m=>m.name==='ExecuteControlActionAsync');
        assert.equal(power.length,4);
        assert.deepEqual(power.filter(m=>m.recommendedTool==='vm_power').map(m=>m.apiId),
          ['M:ExHyperV.Services.VmPowerService.ExecuteControlActionAsync(System.Guid,ExHyperV.Models.VmPowerAction)']);
      }
      for (const [query,tool] of [['GetHostDisksAsync','host_disks'],['GetAvailableSwitchesAsync','host_switches'],
        ['GetVmGpuAssignmentsAsync','vm_gpu_assignments'],['GetHyperVDiagnosticsAsync','host_hyperv_status']]) {
        const match=(await lookup(query)).find(m=>m.recommendedTool===tool);
        assert(match,query);
        assert.equal(match.via,tool==='host_hyperv_status'?tool:'capability_query');
      }
      const routes = new Map();
      const discovered = new Set();
      for (let offset = 0; offset < native.size; offset += 6) {
        const page = await call('capability_search', { offset });
        assert.equal(page.total, native.size);
        for (const item of page.entries) {
          assert(!discovered.has(item.tool));
          discovered.add(item.tool);
          routes.set(item.tool, item.via);
          const detail = await call('capability_search', { query: item.tool });
          assert(names.has(detail.via));
          assert.equal(detail.via, item.via);
          assert.equal(detail.layout, item.layout);
          assert.equal(detail.layout,detail.via===item.tool?'direct':
            detail.via==='capability_execute' && !detail.inputSchema.properties.arguments ? 'flat':'nested');
          const original = native.get(item.tool);
          assert.deepEqual(detail.inputSchema, original.inputSchema, item.tool);
          if (detail.via !== item.tool)
            assert.equal(detail.via, original.annotations?.readOnlyHint ? 'capability_query' :
              ['core_operation_cancel','core_operation_release','core_object_release','server_task_release'].includes(item.tool)
                ? 'capability_cleanup' : 'capability_execute');
        }
      }
      assert.deepEqual(discovered, new Set(native.keys()));
      const bytes = values => Buffer.byteLength(JSON.stringify(values));
      return { tools, outcomes:await probe(snapshot.native, routes), initialBytes: bytes(tools), nativeBytes: bytes(snapshot.native), count: native.size };
    }
    if (snapshot) {
      const names = new Set(tools.map(t => t.name));
      if(names.has('vm_set_memory') && names.has('vm_set_cpu'))
        assert(!hello.instructions.includes('vm_resize'));
      for(const t of tools.filter(t=>['vm_checkpoint_create','vm_create_checkpoint'].includes(t.name))){
        const fields=t.inputSchema.properties;
        assert(fields.checkpointName);
        if(t.name==='vm_checkpoint_create')assert(fields.vmId && !fields.name);
        else assert(fields.name && !fields.vmId);
      }
      for (const name of ['server_info','host_hyperv_status','vm_query','server_requests'])
        assert(names.has(name), snapshot.profile + ' missing ' + name);
      for (const ref of hello.instructions.match(/\b(?:vm|server|core|host|console|gpu|os)_[a-z0-9_]+\b/g) ?? [])
        assert(names.has(ref), snapshot.profile + ' points to unavailable ' + ref);
      for (const t of tools.filter(t => ['vm_set_memory','vm_set_cpu','vm_resize','vm_power','console_connect','console_rollback','vm_checkpoint_create'].includes(t.name)))
        assert(t.inputSchema.properties.requestKey, t.name + ' missing requestKey');
      const path = join(snapshot.directory, snapshot.profile + '-' + snapshot.language + '.json');
      tools.sort((a, b) => a.name.localeCompare(b.name));
      if (snapshot.save) await writeFile(path, JSON.stringify(tools, null, 2) + '\n');
      const outcomes = await probe(tools);
      return { tools, outcomes };
    }
    assert(tools.some(t => t.name === 'server_requests'));
    if (!labPhase && exe !== previousExe) {
      for (const search of ['VM memory', '虚拟机 内存', 'GetVmMemorySettingsAsync']) {
        const page = await call('core_api_list', { search, limit: 5 });
        assert(page.entries.every(item => item.readOnly));
        const memory = page.entries.find(item => item.name === 'GetVmMemorySettingsAsync');
        assert(memory, search + ' missed memory settings in the first five results');
        assert.equal(memory.invokeTool, 'core_api_query');
        assert.equal(memory.recommendedTool, 'vm_memory_get');
        assert(memory.requiredArguments.includes('vmId'));
        const signature = await call('core_api_describe', {apiId:memory.apiId});
        for(const item of [memory, signature]){
          assert.equal(item.readOnly, true);
          assert(!('canRead' in item || 'canWrite' in item));
        }
      }
      const hidden = await call('core_api_list', { search: 'SetVmMemorySettingsAsync' });
      assert.equal(hidden.total, 0);
      const docs = await call('core_api_list', { search: 'SetVmMemorySettingsAsync', includeUnavailable: true });
      assert(docs.entries[0].unavailableReason && !docs.entries[0].invokeTool);
    }
    if (labPhase) {
      const key = 'checkpoint-' + vmId;
      if (labPhase === 'write') {
        for (const name of ['vm_memory_get', 'vm_processor_get', 'vm_network_adapters', 'vm_delete_preview'])
          await call(name, { vmId });
        const start = performance.now();
        const connection = await call('console_connect', { vmId, backend: 'RdpBasic', wakeOnBlank: false });
        const firstImageMs = performance.now() - start;
        assert(connection.hasImage);
        console.log(JSON.stringify({ firstImageMs }));
        await call('console_disconnect', { sessionId: connection.session.sessionId });
        await call('vm_checkpoint_create', { vmId, requestKey: key, name: 'mcp-recovery-test' });
      } else {
        const receipt = await call('server_requests', { lookupKey: key });
        assert.equal(receipt.entries[0].state, 'Completed');
        const replay = await rpc('tools/call', { name: 'vm_checkpoint_create',
          arguments: { vmId, requestKey: key, name: 'mcp-recovery-test' } });
        assert.equal(replay.isError, true);
        const checkpoints = await call('vm_checkpoint_list', { vmId });
        assert.equal(checkpoints.nodes.filter(n => n.name === 'mcp-recovery-test' && !n.isLogicalNode).length, 1);
      }
      return;
    }
    assert(!tools.some(t => t.name === 'vm_checkpoint_create'));
    const receipts = await call('server_requests', catalog ? { lookupKey: 'package-test' } : {});
    assert(receipts.entries.some(r => r.id === receiptId && r.state === 'Completed'));
    if (!catalog) return;
    const index = documents.get('index');
    const sampledAliases = new Set();
    const versionsById = new Map(index.versions.map(v => [v.id, v]));
    for (const alias of index.aliases) {
      const version = versionsById.get(alias.baseVersionId);
      assert(version, alias.id);
      const group = [version.categoryId, alias.kind, alias.architecture].join('/');
      if (sampledAliases.has(group)) continue;
      sampledAliases.add(group);
      const result = await call('os_catalog_get', { id: alias.id });
      assert.equal(result.id, version.id, alias.id);
      if (alias.architecture) assert.equal(result.architecture, alias.architecture, alias.id);
    }
    const times = [];
    for (const category of index.categories) {
      const expected = documents.get(category.id).versions;
      const search = await call('os_catalog_search', { category: category.id, limit: 1 });
      assert.equal(search.matched, expected.length, category.id);
      for (const version of expected) {
        for (const [arch, panel] of Object.entries(version.panels)) {
          const start = performance.now();
          const result = await call('os_catalog_get', { id: version.id, architecture: arch });
          times.push(performance.now() - start);
          assert.equal(result.id, version.id);
          assert.equal(result.architecture, arch);
          assert.deepEqual(result.sources.map(s => [s.provider, s.href, s.kind]),
            panel.sources.map(s => [s.provider, s.href, s.kind ?? null]), version.id + '/' + arch);
        }
      }
    }
    times.sort((a, b) => a - b);
    console.log(JSON.stringify({ categories: documents.size - 1, queries: times.length, aliasSamples: sampledAliases.size,
      medianMs: times[Math.floor(times.length / 2)], p95Ms: times[Math.floor(times.length * .95)] }));
  } finally {
    child.stdin.end();
    const timeout = setTimeout(() => child.kill(), 5000);
    try { await exited; } finally { clearTimeout(timeout); }
  }
}
try {
  if (previousExe) await check(previousExe, false);
  await check(executable, true);
  const directory = process.env.EXHYPERV_TEST_TOOL_SNAPSHOTS;
  if (directory) {
    await mkdir(directory, { recursive: true });
    for (const language of ['en', 'zh-CN']) {
      for (const access of ['read', 'manage']) {
        const options = ['--profile', 'full', '--access',access,'--loading','all'];
        const native = await check(executable, false, undefined, { language, options });
        const args = { language, options: ['--access', access], access, native, probe:Boolean(reference) };
        const actual = await check(executable, false, undefined, args);
        if (reference) assert.deepEqual(actual, await check(reference, false, undefined, args));
        const { tools, outcomes, ...stats } = actual;
        console.log(JSON.stringify({ access, language, exposed: tools.length, probes:Object.keys(outcomes).length, ...stats }));
      }
    }
    for (const profile of ['full', 'vm-manage', 'computer-use']) {
      for (const language of ['en', 'zh-CN']) {
        const snapshot = { profile, language, directory, probe: Boolean(reference && profile === 'full') };
        const actual = await check(executable, false, undefined, { ...snapshot, save: true });
        if (reference) {
          const expected = await check(reference, false, undefined, snapshot);
          assert.deepEqual(actual, expected, profile + '/' + language);
          const replies = Object.values(actual.outcomes);
          console.log(JSON.stringify({ profile, language, tools: actual.tools.length, calls: replies.length,
            successfulCalls: replies.filter(reply => !reply.error).length }));
        }
      }
    }
  }
  if (labVmId) {
    await check(executable, false, 'write');
    await check(executable, false, 'reconnect');
  }
  if (previousExe) await check(previousExe, false);
} finally {
  server.closeAllConnections();
  await new Promise(resolveClose => server.close(resolveClose));
  await rm(state, { recursive: true, force: true });
}
