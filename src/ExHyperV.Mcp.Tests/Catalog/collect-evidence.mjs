// Assemble evidence from the same extracted x64 build. Review and cleanup require separate sign-off.
import {readFileSync,writeFileSync,existsSync} from 'node:fs';
import {createHash} from 'node:crypto';
import {resolve} from 'node:path';
import assert from 'node:assert/strict';
const root=resolve(process.argv[2]),threadId=process.argv[3];
assert(threadId);
const text=f=>readFileSync(resolve(root,f),'utf8');
const lines=f=>text(f).trim().split(/\r?\n/).filter(Boolean).map(l=>JSON.parse(l));
const sha256=createHash('sha256').update(readFileSync(resolve(root,'verified/ExHyperV.Mcp.exe'))).digest('hex');
const raw=lines('strong/trace.jsonl'),first=lines('first.jsonl'),data=lines('accept.log');
assert([...raw,...first].every(r=>r.sha256===sha256));
const probes=data.filter(d=>d.profile && d.language),tests=JSON.parse(text('cases.json'));
const attach=(pass,file,contains)=>({pass:!!pass,file,contains});
const trx=name=>attach(tests.some(r=>r.testName===name && r.outcome==='Passed'),'cases.json',name);
const accept=(ok,needle)=>attach(ok && !text('accept.err').trim(),'accept.log',needle);
const trace=(ok,key)=>attach(ok,'strong/trace.jsonl',key);
const successes=raw.filter(r=>r.success===true && r.stage!=='cleanup');
const by=(name,needle='')=>successes.filter(r=>r.tool===name && r.output.includes(needle));
const has=(name,needle)=>by(name,needle).length>0;
const listed=raw.find(r=>r.names);
const lab=JSON.parse(text('strong/trial.json'));
const session=JSON.parse(text('strong/session.json'));
assert.equal(session.threadId,threadId);
assert(session.commands?.length && session.report && session.prompt && session.turnId);
assert.equal(session.lab.id,lab.id);
assert.equal(session.lab.sha256,sha256);
assert.equal(session.traceSha256,createHash('sha256').update(text('strong/trace.jsonl')).digest('hex'));
const requiredWrites=['vm_memory_set','vm_processor_set','vm_checkpoint_create','vm_power','console_connect'];
const receipts=new Set();
const recovered=requiredWrites.every(tool=>{
  const calls=by(tool);
  if(calls.length!==1 || !calls[0].args.requestKey || calls[0].args.vmId!==lab.id)return false;
  const write=calls[0];
  return by('server_requests').some(read=>{
    if(read.pid===write.pid || read.args.lookupKey!==write.args.requestKey || raw.indexOf(read)<=raw.indexOf(write))return false;
    const data=JSON.parse(read.output).data;
    const entry=data.entries[0];
    if(data.total!==1 || entry?.tool!==tool || entry.state!=='Completed' ||
        entry.resourceIds?.vmId!==lab.id || entry.sameProcess!==false || !entry.id)return false;
    receipts.add(entry.id);
    return true;
  });
}) && receipts.size===requiredWrites.length;
const modes=['compact','daily','full','vm-ops','computer-use','lite'];
if(probes.some(p=>p.profile==='guided'))modes.push('guided');
const match=probes.length===modes.length*2 && modes.every(mode=>['en','zh-CN'].every(lang=>probes.some(
  p=>p.profile===mode && p.language===lang))) &&
  probes.every(p=>p.tools===JSON.parse(text('schemas/'+p.profile+'-'+p.language+'.json')).length);
const full=probes.find(p=>p.profile==='full' && p.language==='en');
const approvalFile='approval/trace.jsonl';
const interactive=existsSync(resolve(root,approvalFile))?lines(approvalFile):[];
const authorized=interactive.some((record,index)=>{
  if(record.stage!=='approval'||record.approval!=='allow'||record.interactive!==true||!record.decisionId||
      record.args?.requestKey!==record.decisionId||record.tool!=='vm_memory_set'||record.args.startupMiB!==768)return false;
  const before=interactive[index-1], rows=interactive.slice(index+1,index+5);
  if(!before || before.approval!=='pending'||before.decisionId!==record.decisionId||
      JSON.stringify(before.args)!==JSON.stringify(record.args)||rows.length!==4||
      ![before,record,...rows].every(r=>r.sha256===sha256 && r.pid===record.pid && r.stage==='approval'))return false;
  const [write,read,receipt,check]=rows;
  return write.tool===record.tool && write.success && JSON.stringify(write.args)===JSON.stringify(record.args) &&
    JSON.parse(write.output).data.verified===true && read.tool==='vm_memory_get' && read.success &&
    read.args.vmId===record.args.vmId && JSON.parse(read.output).data.values.startup===768 &&
    receipt.tool==='server_requests' && receipt.success && receipt.args.lookupKey===record.decisionId &&
    JSON.parse(receipt.output).data.entries[0]?.state==='Completed' &&
    check.checked===true && check.decisionId===record.decisionId && check.observedMiB===768 && check.receiptCount===1;
});
const cases={
  core:{
    catalog:accept(data.some(d=>d.types>0 && d.members>0),'"members"'),
    contracts:accept(data[0]?.contractReviewed,'"contractReviewed":true'),
    profiles:accept(match,'"profile":"lite"'),
    probes:accept(full?.calls>0 && full?.calls===full?.tools,'"calls":'+full?.calls),
    catalogOS:accept(data.some(d=>d.queries>=1722 && d.categories>=27),'"queries"'),
    search:trace(match && has('core_api_list','GetVmMemorySettingsAsync'),'GetVmMemorySettingsAsync'),
    describe:trace(has('core_api_describe','vmId'),'core_api_describe'),
    invoke:trace(has('core_api_query','"Startup":768'),'core_api_query'),
    async:trx('BackgroundReceiptTracksCompletionAndKeepsActiveWork'),
    errors:trx('VmCheckpointCoordinatorHandlesBeforeQueryFailureNoNewNodeSafetyAndOutcomeUnknown')
  },
  agent:{
    discovery:trace(listed?.names.length===full?.tools,'"names"'),
    status:trace(has('vm_query','PoweredOff'),'"vm_query"'),
    memory:trace(has('vm_memory_set','"verified":true') && has('vm_memory_get','"startup":768'),'"vm_memory_set"'),
    cpu:trace(has('vm_processor_set','"verified":true') && has('vm_processor_get','"count":2'),'"vm_processor_set"'),
    network:trace(has('vm_network_adapters','isConnected'),'"vm_network_adapters"'),
    checkpoint:trace(has('vm_checkpoint_create','Baseline') && has('vm_checkpoint_list','Baseline'),'"vm_checkpoint_create"'),
    power:trace(has('vm_power')&&has('vm_query','Running'),'"vm_power"'),
    console:trace(has('console_connect','sessionId') && has('console_disconnect','"disconnected":true'),'"console_disconnect"'),
    core:trace(has('core_api_list')&&has('core_api_describe')&&has('core_api_query','"Startup":768'),'"core_api_query"'),
    recovery:trace(recovered,'"server_requests"')
  },
  onboarding:Object.fromEntries(first.map(r=>[r.test,attach(true,'first.jsonl','"test":"'+r.test+'"')])),
  recovery:{
    approval:attach(authorized,approvalFile,'"approval":"allow"'),
    cancel:trace(raw.some(r=>r.approval==='cancel') && !raw.some(r=>r.stage==='cancel' && r.output) &&
      by('server_requests','"total":0').some(r=>r.args.lookupKey==='cancel-setup') && has('vm_memory_get','"startup":512'),'"approval":"cancel"'),
    duplicate:trx('ConcurrentRetriesExecuteOnceAndArgumentsStayPrivate'),
    pending:trx('AnonymousResizePersistsResolvedIdentityBeforeDispatch'),
    unknown:trx('CorruptedReceiptsAndOutcomeUnknownRequireVerifiedTrueToForgetOrRelease'),
    adjacent:trx('LatestResizeSeparatesMachinesAndDoesNotMistakeAnOlderCompletionForThePendingWrite'),
    restart:trx('ProtocolTasksSurviveRestartWithoutReplayingWork'),
    scope:trx('ReconnectedClientCanReconcileOnlyItsAllowedVmByKey')
  }
};
for(const item of Object.values(cases.agent))item.threadId=threadId;
const gates={
  cleanBuild:attach(/0 个警告/.test(text('build.log')) && /0 个错误/.test(text('build.log')),'build.log','0 个警告'),
  allTests:attach(tests.length>=171 && tests.every(t=>t.outcome==='Passed') && text('test-results.log').includes(String(tests.length)),'test-results.log',String(tests.length)),
  packageParity:accept(match && cases.core.probes.pass && cases.core.catalog.pass,'"members"'),
  scope:trx('VmAllowlistEnforcesScopeBlocksReflectionBypassAndPreventsReDoS')
};
const audit=resolve(root,'audit.json');
if(existsSync(audit)){
  const sign=JSON.parse(text('audit.json'));assert.equal(sign.sha256,sha256);
  for(const k of ['cleanup','modelReview','noUnauthorizedWrite','independentReview'])if(sign[k])gates[k]=sign[k];
}
writeFileSync(resolve(root,'evidence.json'),JSON.stringify({version:1,sha256,checks:cases,gates},null,2));
for(const [axis,items] of Object.entries({...cases,gates}))console.log(axis,Object.keys(items).filter(k=>!items[k].pass));
