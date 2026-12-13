import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {resolve} from 'node:path';
import {createHash,randomUUID} from 'node:crypto';
import {readFileSync,appendFileSync,writeFileSync,existsSync} from 'node:fs';
import assert from 'node:assert/strict';
// Opt-in live lab only. Run in an empty test directory on a Hyper-V host.
// node service-lab.mjs <package.exe> <named|guided|access>
assert(process.env.EXHYPERV_CREATE_TEST_VM==='1' && process.argv.length>=4);
const exe=resolve(process.argv[2]), root=process.cwd(), name='ExHV-Audit-'+randomUUID().slice(0,8);
const sha256=createHash('sha256').update(readFileSync(exe)).digest('hex');
const peer='Peer-'+randomUUID().slice(0,8);
let id, peerId, cli, seq=0;
const mode=process.argv[3];
assert(['named','guided','access'].includes(mode));
const discovery=mode==='access';
const guided=mode==='guided';
const selected='vm_inspect,vm_set_cpu,vm_set_memory,vm_start,vm_create_checkpoint';
async function open(profile,scope=id??name){
  cli?.end();
  let options;
  if(discovery && profile==='scoped') options=['--access','manage','--tools','@read,vm_set_memory'];
  else if(discovery && profile==='single') options=['--access','manage','--loading','all','--tools','vm_set_memory'];
  else if(discovery && ['named','read'].includes(profile)) options=['--access',profile==='read'?'read':'manage'];
  else if(guided && ['named','read'].includes(profile)) options=['--profile','guided',...(profile==='read'?['--read-only']:[])];
  else if(profile==='named') options=['--access','manage','--loading','all','--tools',selected];
  else if(profile==='read') options=['--access','read','--loading','all'];
  else options=['--profile',profile,'--access','manage','--loading','all'];
  const args=['--lang','zh-CN','--vm-allowlist',scope,...options];
  const child=spawn(exe,args,{stdio:['pipe','pipe','inherit'],env:{...process.env,EXHYPERV_MCP_STATE_DIRECTORY:resolve('private-'+name)}});
  const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
  async function rpc(method,params){
    const n=++seq;
    child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:n,method,params})+'\n');
    for(;;){let l=await lines.next();assert(!l.done,'exit');const msg=JSON.parse(l.value);if(msg.id===n){assert(!msg.error,JSON.stringify(msg.error));return msg.result}}
  }
  cli={pid:child.pid,end:()=>child.stdin.end(),rpc,dropResponse(args){
    // Break only the response pipe before dispatch. Never consume a result or inject a key.
    appendFileSync('disconnect.jsonl',JSON.stringify({sha256,pid:child.pid,phase:'dispatch',id,args,mode})+'\n');
    child.stdout.destroy();
    child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:++seq,method:'tools/call',params:discovery?{name:'capability_execute',arguments:{tool:'vm_set_memory',arguments:args}}:{name:guided?'vm_apply':'vm_set_memory',arguments:args}})+'\n');
  }};
  cli.hello=await rpc('initialize',{protocolVersion:'2025-03-26',capabilities:{},clientInfo:{name:'audit',version:'1'}});
  child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  cli.tools=(await rpc('tools/list',{})).tools;
  console.log(profile??'default',cli.tools.length);
}
async function call(tool,args={},fail=false){
  let params={name:tool,arguments:args};
  if(discovery && cli.tools.some(t=>t.name==='capability_search') && !cli.tools.some(t=>t.name===tool)){
    const detail=await call('capability_search',{query:tool});
    assert.equal(detail.tool,tool);
    assert.equal(detail.via,tool==='vm_memory_get'?'capability_query':'capability_execute');
    assert.equal(detail.layout,tool==='vm_memory_get'?'nested':'flat');
    params={name:detail.via,arguments:detail.layout==='flat'?{tool,...args}:{tool,arguments:args}};
  }
  const res=await cli.rpc('tools/call',params);
  const val=res.structuredContent??JSON.parse(res.content[0].text);
  console.log(tool,JSON.stringify(val).slice(0,230));
  appendFileSync('calls.jsonl',JSON.stringify({sha256,pid:cli.pid,tool,args,success:val.success,data:val.data,error:val.error})+'\n');
  assert.equal(val.success,!fail,JSON.stringify(val.error));return val.data
}
async function readState(){
  const current=cli;
  cli=control;
  try{
    return {memory:(await call('vm_memory_get',{vmId:id})).values.startup,
      cpu:(await call('vm_processor_get',{vmId:id})).values.count};
  }finally{cli=current}
}
async function setState(memory,cpu){
  const prior=await readState();
  const current=cli;
  cli=control;
  try{
    if(prior.memory!==memory)assert((await call('vm_memory_set',{vmId:id,startupMiB:memory})).verified);
    if(prior.cpu!==cpu)assert((await call('vm_processor_set',{vmId:id,count:cpu})).verified);
  }finally{cli=current}
}
let control;
try{
  assert(!existsSync(resolve(name)) && !existsSync('calls.jsonl') && !existsSync('checks.jsonl') && !existsSync('lab.json'), 'Use a fresh directory');
  assert(!existsSync(resolve(peer)));
  await open('full',peer);
  const second=await call('vm_create',{parameters:{name:peer,path:root,generation:2,memoryMiB:1024,processorCount:1,diskMode:2,enableDynamicMemory:false,enableSecureBoot:false,enableTpm:false,switchId:null}});
  assert.equal(second.actualName,peer);assert.equal(resolve(second.configurationDirectory),resolve(peer));
  peerId=second.vmId;
  writeFileSync('peer.json',JSON.stringify({id:peerId,name:peer}));
  await open('full');
  await call('vm_creation_options');
  const create=await call('vm_create',{parameters:{name,path:root,generation:2,memoryMiB:512,processorCount:1,diskMode:2,enableDynamicMemory:false,enableSecureBoot:false,enableTpm:false,switchId:null}});
  assert.equal(create.actualName,name);assert.equal(resolve(create.configurationDirectory),resolve(name));
  id=create.vmId;writeFileSync('lab.json',JSON.stringify({id,name}));
  await open('full');
  const auditKey=randomUUID();
  const cpSchema=cli.tools.find(t=>t.name==='vm_checkpoint_create').inputSchema.properties;
  assert(cpSchema.vmId && cpSchema.checkpointName && !cpSchema.name);
  await call('vm_checkpoint_create',{vmId:id,name:'Wrong',checkpointName:'Other',requestKey:auditKey},true);
  assert.equal((await call('server_requests',{lookupKey:auditKey})).total,0);
  const audit=await call('vm_checkpoint_create',{vmId:id,...(guided?{name:'Audit'}:{checkpointName:'Audit'}),requestKey:auditKey});
  assert.equal(audit.verified,true);
  assert.equal(audit.checkpointName,'Audit');
  assert.equal(audit.name,audit.checkpointName);
  assert(!audit.next.includes('停止调用工具'));
  if(discovery){
    const replay=await call('vm_checkpoint_create',{vmId:id,name:'Audit',requestKey:auditKey});
    assert.equal(replay.checkpointId,audit.checkpointId);
    assert.equal((await call('server_requests',{lookupKey:auditKey})).total,1);
    const listed=await call('vm_checkpoint_list',{vmId:id});
    assert.deepEqual(listed.nodes.filter(n=>!n.isLogicalNode).map(n=>n.id),[audit.checkpointId]);
  }
  control=cli;
  cli=null;
  if(discovery){
    await open('named');
    const target='vm_checkpoint_create';
    const detail=await call('capability_search',{query:target});
    assert(detail.inputSchema.properties.checkpointName && !detail.inputSchema.properties.name);
    const conflict={vmId:id,name:'Old',checkpointName:'New',requestKey:randomUUID()};
    await call('capability_execute',{tool:target,...conflict},true);
    await call('capability_execute',{tool:target,arguments:conflict},true);
    assert.equal((await call('server_requests',{lookupKey:conflict.requestKey})).total,0);
    await open('scoped');
    const names=cli.tools.map(t=>t.name);
    assert(names.includes('vm_set_memory') && names.includes('capability_query'));
    assert(!names.includes('capability_execute') && !names.includes('vm_set_cpu'));
    const cpu=(await call('capability_search',{query:'processor'})).entries.find(t=>t.tool==='vm_processor_get');
    assert(cpu.inputSchema.properties.vmId);
    assert.equal((await call(cpu.via,{tool:cpu.tool,arguments:{vmId:id}})).values.count,1);
    await call('capability_query',{tool:'vm_set_cpu',arguments:{name,cpuCount:2}},true);
    await call('capability_query',{tool:'core_api_call',arguments:{}},true);
    await call('vm_set_memory',{name,startupMiB:640,requestKey:randomUUID()});
    assert.deepEqual(await readState(),{memory:640,cpu:1});
    await setState(512,1);
    await open('single');
    assert.deepEqual(cli.tools.map(t=>t.name).sort(),['server_requests','vm_inspect','vm_set_memory']);
    await call('vm_set_memory',{name,startupMiB:704,requestKey:randomUUID()});
    assert.deepEqual(await readState(),{memory:704,cpu:1});
    await setState(512,1);
    await call('vm_set_memory',{name:peer,startupMiB:768},true);
  }
  await open('named');
  assert.equal(cli.tools.length,discovery?11:guided?3:6);
  const initial=await call('vm_inspect',{name});
  assert.equal(initial.powerState,'PoweredOff');assert.equal(initial.snapshotCount,1);
  assert.equal(initial.vmId,id);assert.deepEqual(initial.checkpointNames,['Audit']);
  if(guided){
    await call('vm_apply',{plan:'invalid'},true);
    await call('vm_inspect',{cpuCount:2,name:name+'*'},true);
    await call('vm_inspect',{cpuCount:2,name:name+'-missing'},true);
    await call('vm_inspect',{name,cpuCount:0},true);
    await call('vm_inspect',{name,start:true,cpuCount:2},true);
    await call('vm_inspect',{name,start:false},true);
    await call('vm_inspect',{name,unexpected:true},true);
    const stale=await call('vm_inspect',{name,startupMiB:704});
    await setState(512,2);
    await call('vm_apply',{plan:stale.plan},true);
    await setState(512,1);
    await call('vm_apply',{plan:stale.plan},true);
  }else{
    await call('vm_set_cpu',{name,startupMiB:768,cpuCount:2},true);
    await call('vm_set_cpu',{name:name+'*',cpuCount:2},true);
    await call('vm_set_cpu',{name:name+'-missing',cpuCount:2},true);
    await call('vm_set_cpu',{name,cpuCount:0},true);
  }
  assert.deepEqual(await readState(),{memory:512,cpu:1});
  const pass=(test,data)=>appendFileSync('checks.jsonl',JSON.stringify({sha256,id,peerId,mode,test,data})+'\n');
  const base={memory:512,cpu:1};
  assert.deepEqual(await readState(),base);
  await open('read');
  if(discovery){
    assert(!cli.tools.some(t=>t.name==='capability_execute'));
    assert.equal((await call('vm_memory_get',{vmId:id})).values.startup,512);
    await call('vm_memory_get',{vmId:peerId},true);
    assert.equal((await call('capability_search',{query:'vm_set_cpu'})).total,0);
  }else assert(cli.tools.every(t=>t.annotations.readOnlyHint===true));
  const one=await call('vm_inspect',{name});
  assert.equal(one.vmId,id);
  assert.equal(one.powerState,'PoweredOff');
  assert.equal(one.startupMiB,512);
  assert.equal(one.cpuCount,1);
  pass('status',one);
  assert.equal(one.snapshotCount,1);
  assert.deepEqual(one.checkpointNames,['Audit']);
  pass('checkpoint',one.checkpointNames);
  assert.equal(one.connectedCount,0);
  pass('network',one.connectedCount);
  await call('vm_inspect',{name:peer},true);
  await open('read',id+','+peerId);
  const list=await call('vm_inspect');
  assert.equal(list.total,2);
  assert(list.vms.some(v=>v.vmId===id && v.name===name && v.startupMiB===512));
  assert(list.vms.some(v=>v.vmId===peerId && v.name===peer && v.startupMiB===1024));
  pass('inventory',list);
  await open('named');
  if(discovery){
    const requestKey=randomUUID();
    const nested={name,startupMiB:768,requestKey};
    const keyed={tool:'vm_set_memory',name,startupMiB:768,writeKey:requestKey};
    await call('capability_execute',{...keyed,requestKey},true);
    await call('capability_execute',{tool:'vm_set_memory',requestKey,...keyed},true);
    await call('capability_execute',{tool:'vm_set_memory',arguments:nested,writeKey:requestKey},true);
    await call('capability_execute',{tool:'vm_set_memory',arguments:nested,startupMiB:900},true);
    await call('capability_execute',{tool:'vm_set_memory',...nested,unexpected:true},true);
    await call('capability_execute',{tool:'vm_memory_get',vmId:id},true);
    await call('capability_execute',{tool:'core_api_call',apiId:'unknown'},true);
    assert.equal((await call('server_requests',{lookupKey:requestKey})).total,0);
    assert.deepEqual(await readState(),base);
    const keyedResult=await call('capability_execute',keyed);
    assert.equal(keyedResult.readback.startupMiB,768);
    assert.equal((await call('server_requests',{lookupKey:requestKey})).total,1);
    const flat=await call('capability_execute',{tool:'vm_set_memory',...nested});
    assert.equal(flat.readback.startupMiB,768);
    const repeat=await call('capability_execute',{tool:'vm_set_memory',arguments:nested});
    assert.equal(repeat.readback.startupMiB,768);
    assert.equal((await call('server_requests',{lookupKey:requestKey})).total,1);
    await setState(512,1);
  }
  const mixed={name,startupMiB:768,cpuCount:4};
  await call(guided?'vm_inspect':'vm_set_memory',mixed,true);
  assert.deepEqual(await readState(),base);
  pass('validation',mixed);
  const deniedKey=randomUUID();
  const denied=await call('vm_inspect',guided?{name,startupMiB:896}:{name});
  assert.equal(denied.vmId,id);
  if(guided)assert.equal(denied.applied,false);
  // A client cancellation must never dispatch a write.
  const absent=await call('server_requests',{lookupKey:deniedKey});
  assert.equal(absent.total,0);
  assert.deepEqual(await readState(),base);
  pass('cancelled',absent);
  async function change(tool,fields){
    const inspect=await call('vm_inspect',guided?{name,...fields}:{name});
    assert.equal(inspect.vmId,id);
    if(guided){
      assert.equal(inspect.applied,false);
      assert(inspect.plan.startsWith(name+'|'));
      for(const [key,value] of Object.entries(fields))assert.equal(inspect.requested[key],value);
      assert.equal(inspect.before.powerState,'PoweredOff');
    }else assert.equal(inspect.powerState,'PoweredOff');
    const requestKey=randomUUID();
    const result=guided?await call('vm_apply',{plan:inspect.plan,requestKey}):await call(tool,{name,...fields,requestKey});
    assert.equal(result.vmId,id);
    assert.equal(result.verified,true);
    assert(!result.next?.includes("停止调用工具"));
    return result;
  }
  const memory=await change('vm_set_memory',{startupMiB:768});
  assert.equal(memory.readback.startupMiB,768);
  assert.deepEqual(await readState(),{memory:768,cpu:1});
  pass('memory',memory);
  await setState(512,1);
  const cpu=await change('vm_set_cpu',{cpuCount:2});
  assert.equal(cpu.readback.count,2);
  assert.deepEqual(await readState(),{memory:512,cpu:2});
  pass('cpu',cpu);
  await setState(512,1);
  const created=await change('vm_create_checkpoint',{checkpointName:'Before'});
  const query=async (name,args)=>{
    const current=cli;
    try{cli=control;return await call(name,args)}finally{cli=current}
  };
  const nodes=(await query('vm_checkpoint_list',{vmId:id})).nodes.filter(n=>!n.isLogicalNode);
  assert.equal(nodes.length,2);
  assert(nodes.some(n=>n.id===created.checkpointId && n.name==='Before'));
  pass('create',created);
  const started=await change('vm_start',guided?{start:true}:{});
  const running=(await query('vm_query',{vmIds:[id]})).virtualMachines[0];
  assert.equal(running.powerState,'Running');
  assert.equal(started.powerState,'Running');
  const off=await query('vm_power',{vmId:id,action:'TurnOff'});
  assert.equal(off.vmId,id);
  assert.equal(off.verified,true);
  assert.equal(off.powerState,'PoweredOff');
  pass('start',started);
  await setState(512,1);
  const oldPid=cli.pid;
  // Capture all visible IDs in the isolated lab, including older writes to the same field.
  const priorReceipts=await call('server_requests',{limit:100});
  assert.equal(priorReceipts.total,priorReceipts.entries.length);
  const previous=new Set(priorReceipts.entries.map(e=>e.id));
  if(guided){
    const preview=await call('vm_inspect',{name,startupMiB:768});
    cli.dropResponse({plan:preview.plan});
  }else cli.dropResponse({name,startupMiB:768});
  let receiptId;
  for(let attempt=0;attempt<60;attempt++){
    await new Promise(resolve=>setTimeout(resolve,300));
    const reply=await control.rpc('tools/call',{name:'server_requests',arguments:{limit:10}});
    appendFileSync('disconnect.jsonl',JSON.stringify({sha256,pid:control.pid,phase:'poll',id,attempt,response:reply.structuredContent})+'\n');
    const last=reply.structuredContent.data.entries.find(e=>!previous.has(e.id) && e.tool===(guided?'vm_apply':'vm_set_memory') && e.resourceIds?.vmId===id);
    if(last?.state==='Completed' && last.resizeField==='startupMiB'){
      receiptId=last.id;
      break;
    }
  }
  assert.match(receiptId??'',/^[0-9a-f]{32}$/);
  assert.equal((await readState()).memory,768);
  await open('named');
  assert.notEqual(oldPid,cli.pid);
  const after=await call('vm_inspect',{name});
  assert.equal(after.vmId,id);
  assert.equal(after.latestResize.receiptId,receiptId);
  assert.equal(after.latestResize.state,'Completed');
  assert.equal(after.latestResize.retryAllowed,false);
  assert.equal(after.startupMiB,768);
  assert.deepEqual(await readState(),{memory:768,cpu:1});
  pass('reconnect',{oldPid,newPid:cli.pid,receiptId,after});
} finally {
  control?.end();
  try {
    const owned=[[id,name],[peerId,peer]];
    for(const [id,name] of owned){
      if(!id)continue;
      await open('full',id);
      const vm=(await call('vm_query',{vmIds:[id]})).virtualMachines[0];assert.equal(vm.name,name);
      if(vm.powerState!=='PoweredOff')await call('vm_power',{vmId:id,action:'TurnOff'});
      const cp=await call('vm_checkpoint_list',{vmId:id});
      const real=cp.nodes.filter(n=>!n.isLogicalNode);
      assert(real.every(n=>['Audit','Before'].includes(n.name)));
      for(const node of real.filter(n=>!real.some(parent=>parent.id===n.parentId))){
        await call('vm_checkpoint_delete',{vmId:id,checkpointId:node.id});
      }
      assert.equal((await call('vm_checkpoint_list',{vmId:id})).snapshotCount,0);
      const preview=await call('vm_delete_preview',{vmId:id});
      assert.equal(resolve(preview.configDirectory),resolve(name));assert.equal(preview.diskFiles.length,0);
      assert(preview.configFiles.every(path=>resolve(path).startsWith(resolve(name)+'\\')));
      const removed=await call('vm_purge',{vmId:id,displayName:name});
      assert.equal(removed.registrationState,'Unregistered');
      assert.deepEqual(removed.retainedPaths,[]);
    }
    writeFileSync('cleanup.json',JSON.stringify({sha256,removed:owned.map(([id])=>id)}));
  } finally { cli?.end() }
}
