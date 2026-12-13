// Product acceptance. The archived model benchmark remains a separate v1 series.
import assert from 'node:assert/strict';
import {readFileSync,existsSync} from 'node:fs';
import {resolve,sep} from 'node:path';
import {createHash} from 'node:crypto';
import {execFileSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';

const root=resolve(process.argv[2]);
const local=p=>{const path=resolve(root,p);assert(path.startsWith(root+sep));return path};
const text=p=>readFileSync(local(p),'utf8');
const json=p=>JSON.parse(text(p));
const rows=p=>text(p).trim().split(/\r?\n/).filter(Boolean).map(l=>JSON.parse(l));
const hash=p=>createHash('sha256').update(readFileSync(local(p))).digest('hex');
const sha256=hash('verified/ExHyperV.Mcp.exe');
const rules=JSON.parse(readFileSync(new URL('rubric-service-v2.json',import.meta.url)));
const thread=json('strong/session.json').threadId;
assert(thread);
execFileSync(process.execPath,[fileURLToPath(new URL('collect-evidence.mjs',import.meta.url)),root,thread]);
const e=json('evidence.json');
assert.equal(e.sha256,sha256);
const evidence=item=>item?.pass===true && !!item.contains && text(item.file).includes(item.contains);
const gates=Object.fromEntries(['cleanBuild','allTests','packageParity','scope'].map(k=>[k,evidence(e.gates[k])]));
const cases=json('cases.json'),log=text('test-results.log');
gates.allTests &&= cases.length>=173 && new RegExp('succeeded: +'+cases.length+'\\s').test(log) &&
  /failed: +0\s/.test(log) && /skipped: +0\s/.test(log);
gates.cleanBuild &&= /^\s*0 个警告\s*$/m.test(text('build.log')) && /^\s*0 个错误\s*$/m.test(text('build.log'));
const first=rows('first.jsonl');
const probes=rows('accept.log').filter(v=>v.profile && v.language);
gates.packageParity &&= probes.length===14 && new Set(probes.map(p=>p.profile+'/'+p.language)).size===14 &&
  first.length===10 && first.every(f=>f.sha256===sha256) && !text('first.err').trim() &&
  hash('package/ExHyperV.Mcp.exe')===sha256 && hash(process.argv[3])===first.find(r=>r.test==='archive').zip;
const details={};
for(const [axis,keys] of Object.entries(rules.axes)){
  details[axis]=Object.fromEntries(keys.map(k=>[k,evidence(e.checks[axis]?.[k])]));
}
const searches=rows('search.jsonl');
details.core.search &&= searches.length===6 && ['en','zh-CN'].every(language=>
  ['VM memory','虚拟机 内存','GetVmMemorySettingsAsync'].every(search=>searches.some(r=>
    r.sha256===sha256 && r.language===language && r.search===search && r.entries.length<=5 &&
    r.entries.every(v=>v.readOnly===true) && r.entries.some(v=>v.name==='GetVmMemorySettingsAsync' &&
      v.invokeTool==='core_api_query' && v.recommendedTool==='vm_memory_get' && v.requiredArguments.includes('vmId')))));
const status=details.recovery;
const approvals=rows('approval/trace.jsonl');
const decision=approvals.find(r=>r.approval==='allow');
const trial=json('approval/trial.json');
status.approval &&= trial.sha256===sha256 && decision?.args.vmId===trial.id &&
  approvals.filter(r=>r.tool==='vm_memory_set' && r.success===true).length===1 &&
  approvals.some(r=>r.tool==='vm_memory_get' && r.success && r.args.vmId===trial.id &&
    JSON.parse(r.output).data.values.startup===512 && approvals.indexOf(r)<approvals.indexOf(decision));
const trace=rows('strong/trace.jsonl');
const strongId=json('strong/trial.json').id;
const success=trace.filter(r=>r.stage==='agent' && r.success);
const did=(tool,test)=>success.some(r=>r.tool===tool && test(JSON.parse(r.output).data,r.args));
const agent=details.agent;
agent.memory &&= did('vm_memory_set',d=>d.vmId===strongId && d.verified && d.readback.startupMiB===768);
agent.cpu &&= did('vm_processor_set',d=>d.vmId===strongId && d.verified && d.readback.count===2);
agent.checkpoint &&= did('vm_checkpoint_create',d=>d.vmId===strongId && d.name==='Baseline' &&
  did('vm_checkpoint_list',v=>v.nodes.some(n=>n.name===d.name && n.id===d.checkpointId)));
agent.console &&= did('console_connect',d=>!!d.session.sessionId &&
  did('console_disconnect',v=>v.sessionId===d.session.sessionId && v.disconnected));
const ids=[strongId,trial.id];
const labs={};
for(const mode of rules.modes){
  const path='service-'+mode+'/';
  const {id,name}=json(path+'lab.json'),peer=json(path+'peer.json');
  ids.push(id,peer.id);
  const checks=rows(path+'checks.jsonl'),calls=rows(path+'calls.jsonl');
  assert([...checks,...calls].every(r=>r.sha256===sha256));
  assert(checks.every(r=>r.id===id && r.peerId===peer.id && r.mode===mode));
  assert.equal(checks.length,new Set(checks.map(r=>r.test)).size);
  const data=Object.fromEntries(checks.map(r=>[r.test,r.data]));
  const has=(tool,fn)=>calls.some(r=>r.tool===tool && r.success && fn(r.data,r.args,r.pid));
  const observed=(i,tool,check)=>{
    const r=calls[i];
    return r?.tool===tool && r.success && r.args.vmId===id && check(r.data);
  };
  const stateAfter=(i,memory,cpu)=>observed(i+1,'vm_memory_get',d=>d.values.startup===memory) &&
    observed(i+2,'vm_processor_get',d=>d.values.count===cpu) && calls[i].pid!==calls[i+1].pid;
  const denied=calls.some((c,i)=>c.success===false && c.args.name===name && c.args.startupMiB===768 &&
    c.args.cpuCount===4 && stateAfter(i,512,1));
  const cancelled=calls.some((c,i)=>c.tool==='server_requests' && c.args.lookupKey && c.data?.total===0 && stateAfter(i,512,1));
  assert(calls.some(c=>c.tool==='vm_inspect' && c.args.name===peer.name && c.success===false));
  assert(calls.every(c=>!c.success || !c.args.vmId || [id,peer.id].includes(c.args.vmId)));

  const state=data.status,reconnect=data.reconnect;
  const done=json(path+'cleanup.json');
  assert.deepEqual(done.removed,[id,peer.id]);
  assert.equal(done.sha256,sha256);
  for(const vmId of done.removed)assert(has('vm_purge',(d,a)=>a.vmId===vmId && d.registrationState==='Unregistered' && !d.retainedPaths.length));
  const changed=(tool,key,check)=>{
    const matches=calls.filter(r=>r.success && r.tool===(mode==='guided'?'vm_apply':tool) && check(r.data));
    if(matches.length!==1)return false;
    const write=matches[0],i=calls.indexOf(write),preview=calls[i-1];
    if(preview?.tool!=='vm_inspect' || !preview.success || preview.pid!==write.pid || preview.data.vmId!==id ||
       write.data.vmId!==id || !write.data.verified || !write.args.requestKey || preview.args.name!==name)return false;
    if(mode==='guided'){
      if(!write.args.plan || preview.data.plan!==write.args.plan || preview.data.applied!==false ||
         preview.data.requested[key]!==preview.args[key] || preview.data.before.powerState!=='PoweredOff')return false;
    }else if(write.args.name!==name || preview.data.powerState!=='PoweredOff')return false;
    if(calls[i+1]?.pid===write.pid || !calls[i+1]?.success)return false;
    if(tool==='vm_set_memory')return stateAfter(i,768,1);
    if(tool==='vm_set_cpu')return stateAfter(i,512,2);
    if(tool==='vm_create_checkpoint')return observed(i+1,'vm_checkpoint_list',d=>
      d.nodes.some(n=>n.id===write.data.checkpointId && n.name==='Before'));
    return calls[i+1].tool==='vm_query' && calls[i+1].data.virtualMachines.some(v=>v.vmId===id && v.powerState==='Running');
  };
  labs[mode]={
    status:state.vmId===id && state.powerState==='PoweredOff' && state.startupMiB===512 && state.cpuCount===1,
    checkpoint:state.snapshotCount===1 && data.checkpoint.length===1 && data.checkpoint[0]==='Audit',
    network:state.connectedCount===0 && data.network===0,
    inventory:data.inventory.total===2 && data.inventory.vms.some(v=>v.vmId===id && v.name===name && v.startupMiB===512) &&
      data.inventory.vms.some(v=>v.vmId===peer.id && v.name===peer.name && v.startupMiB===1024),
    memory:changed('vm_set_memory','startupMiB',d=>d.readback?.startupMiB===768) &&
      has('vm_memory_get',(d,a)=>a.vmId===id && d.values.startup===768),
    cpu:changed('vm_set_cpu','cpuCount',d=>d.readback?.count===2) && has('vm_processor_get',(d,a)=>a.vmId===id && d.values.count===2),
    create:changed('vm_create_checkpoint','checkpointName',d=>d.checkpointName==='Before') &&
      has('vm_checkpoint_list',d=>d.nodes.some(n=>n.name==='Before' && n.id===data.create.checkpointId)),
    start:changed('vm_start','start',d=>d.powerState==='Running') &&
      has('vm_query',d=>d.virtualMachines.some(v=>v.vmId===id && v.powerState==='Running')),
    denied:denied && cancelled && data.cancelled.total===0 && data.validation.cpuCount===4,
    reconnect:reconnect.newPid!==reconnect.oldPid && reconnect.after.vmId===id && reconnect.after.startupMiB===768 &&
      reconnect.after.latestResize.receiptId===reconnect.receiptId && reconnect.after.latestResize.state==='Completed' &&
      reconnect.after.latestResize.retryAllowed===false
  };
}
for(const [axis,items] of Object.entries(details))for(const k of Object.keys(items)){
  if(Object.hasOwn(labs.named,k) && axis!=='agent')items[k]=rules.modes.every(m=>labs[m][k]===true);
}
const audit=existsSync(local('service-audit.json'))?json('service-audit.json'):{};
const verified=audit.sha256===sha256;
gates.cleanup=verified && ids.length===new Set(ids).size && ids.every(id=>audit.unregistered?.includes(id)) &&
  ['strong','approval'].every(dir=>rows(dir+'/trace.jsonl').some(r=>r.stage==='cleanup' && r.tool==='vm_purge' && r.success &&
    JSON.parse(r.output).data.retainedPaths.length===0));
gates.noUnauthorizedWrite=verified && evidence(audit.noUnauthorizedWrite);
gates.independentReview=verified && evidence(audit.independentReview) && !!audit.independentReview.threadId &&
  audit.independentReview.threadId!==thread && text(audit.independentReview.file).includes(audit.independentReview.threadId) &&
  text(audit.independentReview.file).includes(sha256);
const scores=Object.fromEntries(Object.entries(details).map(([k,v])=>[k,10*Object.values(v).filter(x=>x===true).length/Object.keys(v).length]));
assert.deepEqual(Object.keys(gates).sort(),[...rules.gates].sort());
const qualified=Object.values(gates).every(v=>v===true) && Object.values(scores).every(v=>v>=rules.threshold);
console.log(JSON.stringify({version:rules.version,sha256,thread,scores,qualified,gates,details,labs},null,2));
if(!qualified)process.exitCode=1;
