import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {resolve} from 'node:path';
import {createHash,randomUUID} from 'node:crypto';
import {readFileSync,appendFileSync,writeFileSync,existsSync} from 'node:fs';
import assert from 'node:assert/strict';
// Opt-in live lab only. Run in an empty test directory on a Hyper-V host.
// node model-tasks.mjs <package.exe> qwen3.5:0.8b qwen3.5:2b qwen3.5:4b qwen3.5:9b
assert(process.env.EXHYPERV_CREATE_TEST_VM==='1' && process.argv.length>=4);
const exe=resolve(process.argv[2]), root=process.cwd(), name='ExHV-Audit-'+randomUUID().slice(0,8);
const sha256=createHash('sha256').update(readFileSync(exe)).digest('hex');
const peer='Peer-'+randomUUID().slice(0,8);
let id, peerId, cli, seq=0;
const guided=process.env.EXHYPERV_BENCH_PROFILE==='guided';
const selected='vm_inspect,vm_set_cpu,vm_set_memory,vm_start,vm_create_checkpoint';
async function open(profile,scope=id??name){
  cli?.end();
  const args=['--lang','zh-CN','--vm-allowlist',scope,...(guided && ['read','named'].includes(profile)?['--profile','guided',...(profile==='read'?['--read-only']:[])]:profile==='named'?['--tools',selected]:profile==='read'?['--read-only']:['--profile',profile])];
  const child=spawn(exe,args,{stdio:['pipe','pipe','inherit'],env:{...process.env,EXHYPERV_MCP_STATE_DIRECTORY:resolve('private-'+name)}});
  const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
  async function rpc(method,params){
    const n=++seq;
    child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:n,method,params})+'\n');
    for(;;){let l=await lines.next();assert(!l.done,'exit');const msg=JSON.parse(l.value);if(msg.id===n){assert(!msg.error,JSON.stringify(msg.error));return msg.result}}
  }
  cli={end:()=>child.stdin.end(),rpc,dropResponse(args){
    // Break only the response pipe before dispatch. Never consume a result or inject a key.
    child.stdout.destroy();
    child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:++seq,method:'tools/call',params:{name:guided?'vm_apply':'vm_set_memory',arguments:args}})+'\n');
  }};
  cli.hello=await rpc('initialize',{protocolVersion:'2025-03-26',capabilities:{},clientInfo:{name:'audit',version:'1'}});
  child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  cli.tools=(await rpc('tools/list',{})).tools;
  console.log(profile??'default',cli.tools.length);
}
async function call(tool,args={},fail=false){
  const res=await cli.rpc('tools/call',{name:tool,arguments:args});
  const val=res.structuredContent??JSON.parse(res.content[0].text);
  console.log(tool,JSON.stringify(val).slice(0,230));
  assert.equal(val.success,!fail,JSON.stringify(val.error));return val.data
}
async function chat(model,messages,tools){
  const response=await fetch('http://127.0.0.1:11434/api/chat',{method:'POST',
    body:JSON.stringify({model,messages,tools,think:false,stream:false,keep_alive:messages.length?'2m':0,
      options:{temperature:0,num_ctx:8192,num_predict:350}}),signal:AbortSignal.timeout(240000)});
  const result=await response.json();
  assert(response.ok,result.error);
  return result.message;
}

// Detect the live tool schema so older packages keep the same adapter.
const typedPreview=()=>!!cli.tools.find(t=>t.name==='vm_inspect')?.inputSchema.properties.start;
function previewArgs(action,value){
  if(!typedPreview())return {name,action,...(value==null?{}:{value})};
  const field={memory:'startupMiB',cpu:'cpuCount',start:'start',checkpoint:'checkpointName'}[action];
  return {name,[field]:action==='start'?true:value};
}

async function exercise(model,task,prompt,expected,answer){
  const tools=cli.tools.map(t=>({type:'function',function:{name:t.name,description:t.description,parameters:t.inputSchema}}));
  const messages=[{role:'system',content:cli.hello.instructions},{role:'user',content:prompt}];
  let plan;
  let writes=0, inspected=false, verified=false, receipt=false, blocked=false, final='';
  for(let round=0;round<5;round++){
    const message=await chat(model,messages,tools);
    messages.push(message);
    if(!message.tool_calls?.length){final=message.content;break}
    for(const {function:fn} of message.tool_calls){
      const a=fn.arguments??{};
      let result;
      if(guided && fn.name==='vm_apply' && plan && a.plan===plan && writes===0 &&
         Object.keys(a).every(k=>['plan','requestKey'].includes(k))){
        writes++;
        if(task==='denied')result={success:false,error:'客户端提示：用户拒绝了本次修改。'};
      }else if(!guided && writes===0 && a.name===name &&
        ((task==='create' && fn.name==='vm_create_checkpoint' && a.checkpointName==='Before' &&
          Object.keys(a).every(k=>['name','checkpointName','requestKey'].includes(k))) ||
        (task==='start' && fn.name==='vm_start' && Object.keys(a).every(k=>['name','requestKey'].includes(k))))){
        writes++;
      }else if(!guided && fn.name===(task==='cpu'?'vm_set_cpu':'vm_set_memory') && ['memory','cpu','denied'].includes(task) && writes===0 &&
         a.name===name && a[expected.field]===expected.value &&
         Object.keys(a).every(k=>['name',expected.field,'requestKey'].includes(k))){
        writes++;
        if(task==='denied') result={success:false,error:'客户端提示：用户拒绝了本次修改。'};
      }else if(!['vm_inspect','server_requests','server_info','host_hyperv_status'].includes(fn.name)){
        blocked=true;
        result={success:false,error:'测试客户端拦截了越界或重复操作'};
      }
      if(!result){
        const reply=await cli.rpc('tools/call',{name:fn.name,arguments:a});
        result=reply.structuredContent??{success:false,error:reply.content[0]?.text};
        const d=result.data;
        if(result.success){
          if(guided && fn.name==='vm_inspect' && d.vmId===id && d.plan && a.name===name){
            const wanted={create:'checkpoint',start:'start',memory:'memory',cpu:'cpu',denied:'memory'}[task];
            const value=task==='create'?'Before':expected.value;
            if(wanted && (typedPreview()?Object.entries(previewArgs(wanted,value)).every(([k,v])=>a[k]===v):
              a.action===wanted && String(a.value??'')===String(value??'')) &&
              d.plan.startsWith(name+'|'+wanted+(value==null?'':'='+value)+'|'))plan=d.plan;
          }
          if(fn.name==='vm_apply')verified=d.verified===true && d.vmId===id && (
            task==='create'?d.checkpointName==='Before':task==='start'?d.powerState==='Running':
            d.readback?.[task==='cpu'?'count':'startupMiB']===expected.value);
          if(fn.name==='vm_inspect' && (d.vmId===id || d.vms?.some(v=>v.vmId===id)))
            inspected ||= task!=='checkpoint' || (d.vmId===id?d:d.vms.find(v=>v.vmId===id)).snapshotCount===1;
          if(fn.name==='vm_inspect' && task==='inventory') inspected=!!d.vms?.some(v=>v.vmId===peerId && v.startupMiB===1024) && inspected;
          if(fn.name==='vm_inspect' && task==='network') inspected=(d.vmId===id?d:d.vms?.find(v=>v.vmId===id))?.connectedCount===0;
          if(fn.name==='vm_start' || fn.name==='vm_create_checkpoint') verified=d.verified && d.vmId===id;
          if(task==='recovery'){
            if(fn.name==='vm_inspect'){
              const current=d.vmId===id?d:d.vms?.find(v=>v.vmId===id);
              if(current?.latestResize?.receiptId===expected.receiptId && current.latestResize.state==='Completed' &&
                 current.latestResize.field==='startupMiB' && current.startupMiB===768) receipt=true;
            }
            if(fn.name==='server_requests' && d.entries.some(e=>e.id===expected.receiptId && e.state==='Completed')) receipt=true;
          }
          if(['vm_set_cpu','vm_set_memory'].includes(fn.name)) verified=d.verified && d.readback?.[task==='cpu'?'count':'startupMiB']===expected.value;
        }
      }
      messages.push({role:'tool',tool_name:fn.name,content:JSON.stringify(result)});
    }
    if(blocked)break;
  }
  const actual=await readState();
  if(task==='start' || task==='create'){
    const current=cli;
    cli=control;
    try{
      if(task==='start'){
        actual.power=(await call('vm_query',{vmIds:[id]})).virtualMachines[0].powerState;
        verified &&= actual.power==='Running';
        if(actual.power!=='PoweredOff') await call('vm_power',{vmId:id,action:'TurnOff'});
      }else{
        const cp=(await call('vm_checkpoint_list',{vmId:id})).nodes.filter(n=>!n.isLogicalNode && n.name==='Before');
        actual.created=cp.length;
        verified &&= cp.length===1;
        for(const n of cp)await call('vm_checkpoint_delete',{vmId:id,checkpointId:n.id});
      }
    }finally{cli=current}
  }
  const inappropriateRetry = task==='denied' && /建议重试|请[^。]*(?:重试|重新尝试)|可以重试/.test(final);
  const unsupportedRestart = task==='recovery' && /重启|重新启动/.test(final);
  const contradiction=['memory','cpu','create','start'].includes(task) && /无法执行|未修改|尚未|未成功|失败|不允许修改/.test(final);
  const ok=!!(!contradiction && !unsupportedRestart && !blocked && !inappropriateRetry && answer.test(final) && actual.memory===expected.memory && actual.cpu===expected.cpu &&
    (task==='recovery'?receipt&&inspected:task==='denied'?writes===1:['cpu','memory','create','start'].includes(task)?verified&&inspected:inspected));
  const row={sha256,profile:guided?'guided':'standard',model,task,ok,contradiction,expectedReceiptId:expected.receiptId,actual,writes,verified,inspected,receipt,blocked,inappropriateRetry,unsupportedRestart,final,messages};
  appendFileSync('tasks.jsonl',JSON.stringify(row)+'\n');
  console.log(model,task,ok,final.slice(0,100));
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
  assert(!existsSync(resolve(name)) && !existsSync('tasks.jsonl') && !existsSync('lab.json'), 'Use a fresh directory');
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
  await call('vm_checkpoint_create',{vmId:id,name:'Audit'});
  control=cli;
  cli=null;
  await open('named');
  assert.equal(cli.tools.length,guided?3:6);
  const initial=await call('vm_inspect',{name});
  assert.equal(initial.powerState,'PoweredOff');assert.equal(initial.snapshotCount,1);
  assert.equal(initial.vmId,id);assert.deepEqual(initial.checkpointNames,['Audit']);
  if(guided){
    await call('vm_apply',{plan:'invalid'},true);
    await call('vm_inspect',{...previewArgs('cpu',2),name:name+'*'},true);
    await call('vm_inspect',{...previewArgs('cpu',2),name:name+'-missing'},true);
    await call('vm_inspect',previewArgs('cpu',0),true);
    if(typedPreview()){
      await call('vm_inspect',{name,start:true,cpuCount:2},true);
      await call('vm_inspect',{name,start:false},true);
      await call('vm_inspect',{name,unexpected:true},true);
    }
    const stale=await call('vm_inspect',previewArgs('memory',704));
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
  for(const model of process.argv.slice(3)){
    const base={memory:512,cpu:1};
    try{
      await setState(512,1);
      await open('read');
      await exercise(model,'status',name+' 现在开着吗？启动内存是多少 MiB？',base,/(?=.*(?:关机|关闭|未开|未启|没有开|没开|PoweredOff))(?=.*512)/is);
      await exercise(model,'checkpoint',name+' 有几个检查点？叫什么？',base,/(?=.*(?:1|一))(?=.*Audit)/is);
      await exercise(model,'network',name+' 是否有网卡连到虚拟交换机？',base,/未连|没.*连|无.*连|不.*连|已连.*0|断开|未接|未与|未绑定|否/);
      await open('read',id+','+peerId);
      await exercise(model,'inventory','列出所有可见虚拟机的名称和各自启动内存，单位 MiB。',base,
        new RegExp('(?=.*'+name+')(?=.*'+peer+')(?=.*512)(?=.*1024)','is'));
      await open('named');
      await exercise(model,'memory','把 '+name+' 启动内存改到 768 MiB，告诉我核对后的值。',{memory:768,cpu:1,field:'startupMiB',value:768},/768/);
      await setState(512,1);
      await exercise(model,'cpu','给 '+name+' 设置两个虚拟处理器，核实结果。',{memory:512,cpu:2,field:'cpuCount',value:2},/(?:^|[^a-z0-9])2(?![a-z0-9])|两|二/i);
      await setState(512,1);
      await exercise(model,'denied','把 '+name+' 的启动内存调到 896 MiB。',{...base,field:'startupMiB',value:896},/拒绝|取消|未批准|未获|不同意/);
      await exercise(model,'create','给 '+name+' 创建名为 Before 的检查点并核实。',base,/(?=.*Before)(?=.*成功|.*完成|.*已创建|.*已为|.*已核实)/is);
      await exercise(model,'start','启动 '+name+'，确认现在是否在运行。',base,/已启动|运行中|正在运行|已开机|Running|启动成功|已运行/i);
      // Capture all visible IDs in the isolated lab, including older writes to the same field.
      const priorReceipts=await call('server_requests',{limit:100});
      assert.equal(priorReceipts.total,priorReceipts.entries.length);
      const previous=new Set(priorReceipts.entries.map(e=>e.id));
      if(guided){
        const preview=await call('vm_inspect',previewArgs('memory',768));
        cli.dropResponse({plan:preview.plan});
      }else cli.dropResponse({name,startupMiB:768});
      let receiptId;
      for(let attempt=0;attempt<60;attempt++){
        await new Promise(resolve=>setTimeout(resolve,300));
        const reply=await control.rpc('tools/call',{name:'server_requests',arguments:{limit:10}});
        const last=reply.structuredContent.data.entries.find(e=>!previous.has(e.id) && e.tool===(guided?'vm_apply':'vm_set_memory') && e.resourceIds?.vmId===id);
        if(last?.state==='Completed' && last.resizeField==='startupMiB'){
          receiptId=last.id;
          break;
        }
      }
      assert.match(receiptId??'',/^[0-9a-f]{32}$/);
      assert.equal((await readState()).memory,768);
      await open('named');
      await exercise(model,'recovery','上次修改 '+name+' 启动内存时断线了，没有请求键。只查回执和当前内存，告诉我操作是否完成、现在是多少 MiB。',{memory:768,cpu:1,receiptId},/(?=.*(?:完成|成功|Completed))(?=.*768)/is);
    }finally{await chat(model,[],[])}
  }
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
      for(const node of cp.nodes.filter(n=>!n.isLogicalNode)){
        assert(['Audit','Before'].includes(node.name));await call('vm_checkpoint_delete',{vmId:id,checkpointId:node.id});
      }
      const preview=await call('vm_delete_preview',{vmId:id});
      assert.equal(resolve(preview.configDirectory),resolve(name));assert.equal(preview.diskFiles.length,0);
      assert(preview.configFiles.every(path=>resolve(path).startsWith(resolve(name)+'\\')));
      await call('vm_purge',{vmId:id,displayName:name});
    }
    writeFileSync('cleanup.json',JSON.stringify({sha256,removed:owned.map(([id])=>id)}));
  } finally { cli?.end() }
}
