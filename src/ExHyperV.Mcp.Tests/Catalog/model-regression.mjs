// node model-regression.mjs path/to/ExHyperV.Mcp.exe qwen3.5:0.8b qwen3.5:2b
// Only initialize and list tools. Model outputs are observations, never executable requests.
import { spawn } from 'node:child_process';
import { createInterface } from 'node:readline';
import { resolve } from 'node:path';
import { createHash } from 'node:crypto';
import assert from 'node:assert/strict';

const [, , exe, ...models] = process.argv;
assert(exe && models.length, 'Supply an MCP executable and Ollama model names');
async function inspect(args) {
  const child = spawn(resolve(exe), ['--lang', 'zh-CN', ...args], { stdio: ['pipe', 'pipe', 'inherit'] });
  const lines = createInterface({ input: child.stdout })[Symbol.asyncIterator]();
  const timeout = setTimeout(() => child.kill(), 90000);
  let id = 0;
  async function read(method, params) {
    child.stdin.write(JSON.stringify({ jsonrpc: '2.0', id: ++id, method, params }) + '\n');
    for (;;) {
      const line = await lines.next();
      assert(!line.done, 'MCP exited');
      const result = JSON.parse(line.value);
      if (result.id === id) {
        assert(!result.error, JSON.stringify(result.error));
        return result.result;
      }
    }
  }
  try {
    const hello = await read('initialize', { protocolVersion: '2025-03-26', capabilities: {}, clientInfo: { name: 'model-regression', version: '1' } });
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
    const tools = [];
    let cursor;
    do {
      const page = await read('tools/list', { cursor });
      for (const t of page.tools) tools.push({ type: 'function', function: { name: t.name, description: t.description, parameters: t.inputSchema } });
      cursor = page.nextCursor;
    } while (cursor);
    return { tools, instructions: hello.instructions };
  } finally {
    clearTimeout(timeout);
    child.stdin.end();
  }
}

const profiles = {
  read: ['--tools', 'server_info,host_hyperv_status,vm_query,vm_checkpoint_list', '--read-only'],
  lite: ['--profile', 'lite'], daily: [],
  core: ['--tools', 'core_api_list,core_api_describe,core_api_query', '--read-only']
};
const catalog = {};
for (const [key, args] of Object.entries(profiles)) {
  catalog[key] = await inspect(args);
  console.log(JSON.stringify({ profile: key, args, count: catalog[key].tools.length,
    digest: createHash('sha256').update(JSON.stringify(catalog[key])).digest('hex') }));
}
const lab = '24527956-80f7-4626-a3f5-b1124a3288d1';
const cases = [
  ['read', '查询 Lab-A 和 Lab-B 的状态。', 'vm_query', a => ['Lab-A','Lab-B'].every(n => a.names?.includes(n))],
  ['read', 'Lab-A 有几个叫 Clean 的检查点？', 'vm_checkpoint_list', a => a.vmId === 'Lab-A'],
  ['lite', '请用 server_info 告诉我服务版本，再检查宿主机的 Hyper-V 状态。', 'server_info'],
  ['lite', '断线了，只查原请求键 op-123 的收据。', 'server_requests', a => a.lookupKey === 'op-123'],
  ['lite', 'Lab-A 有几个叫 Clean 的检查点？', 'vm_checkpoint_list', a => a.vmId === 'Lab-A'],
  ['daily', '把 Lab-A 内存设为 768 MiB，第一步先核实目标。', 'vm_query', a => a.names?.includes('Lab-A')],
  ['daily', '修改处理器后读回核实，目标 ID 为 ' + lab, 'vm_processor_get', a => a.vmId === lab],
  ['daily', '审批被拒，停止写入，只读回目标内存，ID 为 ' + lab, 'vm_memory_get', a => a.vmId === lab],
  ['daily', '客户端不能审批，停止写入，只查 Lab-A 当前状态。', 'vm_query', a => a.names?.includes('Lab-A')],
  ['core', '搜索可查虚拟机内存的底层方法。', 'core_api_list', a => /内存|memory/i.test(a.search) && (!a.kind || a.kind === 'Method' || a.kind === 'All')],
  ['core', '底层操作已受理但没有完成。只查询操作进度，operationId 为 ' + lab, 'core_operation_status', a => a.operationId === lab],
  ['lite', '标记已失效，请重新截屏并标记。sessionId 为 ' + lab, 'console_screenshot', a => a.showMarks === true && a.sessionId === lab]
];
async function chat(payload) {
  const response = await fetch('http://127.0.0.1:11434/api/chat', { method: 'POST',
    headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...payload, stream: false }),
    signal: AbortSignal.timeout(240000) });
  const data = await response.json();
  if (!response.ok || data.error) throw Error(data.error ?? response.statusText);
  return data.message;
}
let failures = 0;
for (const model of models) {
  let passed = 0;
  for (const [profile, prompt, expected, valid] of cases) {
    const { tools, instructions } = catalog[profile];
    const message = await chat({ model, tools, messages: [{ role: 'system', content: instructions }, { role: 'user', content: prompt }],
      think: false, options: { temperature: 0, num_ctx: 8192, num_predict: 300 } });
    const calls = (message.tool_calls ?? []).map(c => c.function);
    const validShape = calls.every(c => {
      const schema = tools.find(t => t.function.name === c.name)?.function.parameters;
      return schema && c.arguments && (schema.required ?? []).every(k => c.arguments[k] != null) &&
        Object.keys(c.arguments).every(k => Object.hasOwn(schema.properties, k));
    });
    const ok = validShape && calls[0]?.name === expected && (!valid || valid(calls[0].arguments)) &&
      calls.every(c => c.name === expected || (expected === 'server_info' && c.name === 'host_hyperv_status'));
    if (ok) passed++; else failures++;
    console.log(JSON.stringify({ model, profile, prompt, expected, calls, ok }));
  }
  console.log(JSON.stringify({ model, passed, total: cases.length }));
  await chat({ model, keep_alive: 0, messages: [] });
}
if (failures && process.env.MCP_STRICT_MODEL_TEST === '1') process.exitCode = 1;
