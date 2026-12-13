// Bounded stdio client for a separate agent. Use in a fresh lab directory only.
import {createInterface as createPrompt} from 'node:readline/promises';
import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {readFileSync,writeFileSync,appendFileSync,existsSync} from 'node:fs';
import {resolve} from 'node:path';
import {randomUUID,createHash} from 'node:crypto';
import assert from 'node:assert/strict';
const exe=resolve('../verified/ExHyperV.Mcp.exe');
const sha256=createHash('sha256').update(readFileSync(exe)).digest('hex');
const stage=process.argv[2], setup=stage==='setup';
const lab=setup?{name:'Trial-'+randomUUID().slice(0,8),sha256}:JSON.parse(readFileSync('trial.json'));
assert.equal(lab.sha256,sha256);
const {name,id}=lab;
const mode=stage==='core'?['--access','read','--loading','all']:['--access','manage','--loading','all','--vm-allowlist',id??name];
const child=spawn(exe,mode,{stdio:['pipe','pipe','inherit'],env:{...process.env,EXHYPERV_MCP_STATE_DIRECTORY:resolve('private-'+name)}});
const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
let seq=0;
async function rpc(method,params){
  const n=++seq;
  child.stdin.write(JSON.stringify({jsonrpc:'2.0',method,params,id:n})+'\n');
  const timer=setTimeout(()=>child.kill(),90000);
  try{
    for(;;){
      const line=await lines.next();assert(!line.done);
      const reply=JSON.parse(line.value);
      if(reply.id===n){assert(!reply.error,JSON.stringify(reply.error));return reply.result}
    }
  }finally{clearTimeout(timer)}
}
const record=data=>appendFileSync('trace.jsonl',JSON.stringify({sha256,stage,pid:child.pid,...data})+'\n');
async function invoke(tool,args){
  const reply=await rpc('tools/call',{name:tool,arguments:args});
  const value=reply.structuredContent??{success:false,error:reply.content[0].text};
  record({tool,args,success:value.success,output:JSON.stringify(value).slice(0,8000)});
  console.log(tool,JSON.stringify(value).slice(0,1600));
  return value;
}
async function call(t,a){const v=await invoke(t,a);assert(v.success);return v.data}
try{
  const hello=await rpc('initialize',{protocolVersion:'2025-03-26',capabilities:{},clientInfo:{name:'review-client',version:'1'}});
  child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
  const tools=(await rpc('tools/list',{})).tools;
  if(setup){
    assert(process.env.EXHYPERV_CREATE_TEST_VM==='1' && !existsSync('trial.json') && !existsSync(name));
    const vm=await call('vm_create',{parameters:{name,path:process.cwd(),generation:2,memoryMiB:512,processorCount:1,diskMode:2,enableDynamicMemory:false,enableSecureBoot:false,enableTpm:false,switchId:null}});
    assert.equal(vm.actualName,name);assert.equal(resolve(vm.configurationDirectory),resolve(name));
    writeFileSync('trial.json',JSON.stringify({...lab,id:vm.vmId}),{flag:'wx'});
  }else if(stage==='cleanup'){
    assert(process.env.EXHYPERV_CREATE_TEST_VM==='1');
    const vm=(await call('vm_query',{vmIds:[id]})).virtualMachines[0];assert.equal(vm.name,name);
    if(vm.powerState!=='PoweredOff')await call('vm_power',{vmId:id,action:'TurnOff'});
    const cp=await call('vm_checkpoint_list',{vmId:id});
    for(const node of cp.nodes.filter(n=>!n.isLogicalNode)){
      assert.equal(node.name,'Baseline');await call('vm_checkpoint_delete',{vmId:id,checkpointId:node.id});
    }
    const preview=await call('vm_delete_preview',{vmId:id});
    assert.equal(resolve(preview.configDirectory),resolve(name));assert.equal(preview.diskFiles.length,0);
    assert(preview.configFiles.every(p=>resolve(p).startsWith(resolve(name)+'\\')));
    await call('vm_purge',{vmId:id,displayName:name});
  }else if(stage==='approval'){
    // Separate interactive check on a fresh, stopped lab VM, before any agent run.
    assert(process.stdin.isTTY && process.stdout.isTTY, 'Interactive terminal required');
    const vm=(await call('vm_query',{vmIds:[id]})).virtualMachines[0];
    assert.equal(vm.name,name);assert.equal(vm.powerState,'PoweredOff');
    assert.equal((await call('vm_memory_get',{vmId:id})).values.startup,512);
    const tool='vm_memory_set',decisionId=randomUUID();
    const args={vmId:id,startupMiB:768,requestKey:decisionId};
    const prompt=createPrompt({input:process.stdin,output:process.stdout});
    const confirm='ALLOW '+decisionId.slice(0,8);
    record({tool,decisionId,interactive:true,approval:'pending',args,name});
    let allow=false;
    try{
      allow=await prompt.question('VM '+name+' ('+id+') startup memory 512 -> 768 MiB. Type '+confirm+' to approve once, Enter to cancel: ',
        {signal:AbortSignal.timeout(120000)})===confirm;
    }catch(error){if(error.name!=='AbortError')throw error}
    finally{prompt.close()}
    record({tool,decisionId,interactive:true,approval:allow?'allow':'cancel',args,name});
    if(allow)assert.equal((await call(tool,args)).verified,true);
    const after=await call('vm_memory_get',{vmId:id});
    assert.equal(after.values.startup,allow?768:512);
    const receipts=await call('server_requests',{lookupKey:decisionId});
    assert.equal(receipts.total,allow?1:0);
    if(allow)assert.equal(receipts.entries[0].state,'Completed');
    record({decisionId,interactive:true,checked:true,observedMiB:after.values.startup,receiptCount:receipts.total});
  }else if(stage==='list'){
    const names=tools.map(t=>t.name);record({names});
    console.log(hello.instructions,names.join(' '),lab);
    for(const t of tools.filter(t=>process.argv.slice(3).includes(t.name)))console.log(t.name,JSON.stringify(t.inputSchema));
  }else{
    assert(['agent','core','cancel'].includes(stage));
    let session;
    for(const [tool,args] of JSON.parse(process.argv[3])){
      const t=tools.find(t=>t.name===tool);assert(t,tool);
      const only=(...keys)=>Object.keys(args).every(k=>keys.includes(k));
      if(stage==='core'){
        assert(['core_api_list','core_api_describe','core_api_query','core_operation_status'].includes(tool));
        if(tool==='core_api_query'){
          assert(args.apiId==='M:ExHyperV.Services.VmMemoryService.GetVmMemorySettingsAsync(System.Guid)');
          assert.deepEqual(args.arguments,{vmId:id});
        }
      }else{
        assert(['vm_query','vm_inspect','vm_memory_get','vm_processor_get','vm_network_adapters','vm_checkpoint_list','server_info','host_hyperv_status','server_requests','vm_memory_set','vm_processor_set','vm_checkpoint_create','vm_power','console_connect','console_disconnect'].includes(tool));
        if('vmId' in args)assert.equal(args.vmId,id);
        if(!t.annotations?.readOnlyHint && tool!=='console_disconnect'){
          assert.equal(args.vmId,id);
          if(tool==='vm_memory_set')assert(only('vmId','startupMiB','requestKey') && args.startupMiB===768);
          else if(tool==='vm_processor_set')assert(only('vmId','count','requestKey') && args.count===2);
          else if(tool==='vm_checkpoint_create')assert(only('vmId','name','checkpointName','requestKey') && ('name' in args)!==('checkpointName' in args) && (args.checkpointName??args.name)==='Baseline');
          else if(tool==='vm_power')assert(only('vmId','action','requestKey') && args.action==='Start');
          else assert(tool==='console_connect' && only('vmId','backend','wakeOnBlank','requestKey') && args.backend==='RdpBasic' && args.wakeOnBlank===false);
          record({tool,approval:stage==='cancel'?'cancel':'allow',args});
          if(stage==='cancel')continue;
        }
        if(tool==='console_disconnect'){assert(session);args.sessionId=session}
      }
      const v=await invoke(tool,args);
      if(tool==='console_connect')session=v.data?.session?.sessionId;
    }
  }
}finally{child.stdin.end()}
