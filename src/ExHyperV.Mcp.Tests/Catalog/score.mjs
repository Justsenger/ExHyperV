import {readFileSync,existsSync} from 'node:fs';
import {resolve,sep} from 'node:path';
import {createHash} from 'node:crypto';
import assert from 'node:assert/strict';

const root=resolve(process.argv[2]);
const rules=JSON.parse(readFileSync(new URL('rubric-v1.json',import.meta.url)));
const file=p=>resolve(root,p);
const json=p=>existsSync(file(p))?JSON.parse(readFileSync(file(p),'utf8')):{};
const hash=p=>createHash('sha256').update(readFileSync(file(p))).digest('hex');
const sha256=hash('verified/ExHyperV.Mcp.exe');
const evidence=json('evidence.json'), review=json('review.json');
const missing=[],failed=[],results={},rows=new Map();
if(evidence.sha256!==sha256 || evidence.version!==rules.version) missing.push('evidence identity');
const proof=(key,item)=>{
  if(item && item.pass===false){failed.push(key);return false}
  if(item?.pass!==true || !item.file || !item.contains?.trim() || !file(item.file).startsWith(root+sep) ||
    !existsSync(file(item.file)) || !readFileSync(file(item.file),'utf8').includes(item.contains)){
    missing.push(key);return false
  }
  return true;
};
let profile;
for(const run of rules.runs){
  const path=file('run'+run+'/tasks.jsonl');
  if(!existsSync(path))continue;
  for(const line of readFileSync(path,'utf8').trim().split(/\r?\n/).filter(Boolean)){
    const r=JSON.parse(line),task=r.task==='recovery'?'reconnect':r.task;
    const key=[run,r.model,task].join('/');
    assert(!rows.has(key),'Duplicate trial '+key);
    assert(r.sha256===sha256 && rules.models.includes(r.model) && rules.modelCases.includes(task),'Unexpected trial '+key);
    // The original standard client did not record a profile name.
    const mode=r.profile??'standard';
    profile??=mode;
    assert(['standard','guided'].includes(mode) && mode===profile,'Mixed or invalid model profiles at '+key);
    rows.set(key,r);
  }
}
for(const [axis,scenarios] of Object.entries(rules.axes)){
  let points=0;
  const details={};
  for(const name of scenarios){
    if(!rules.modelCases.includes(name) || axis==='agent'){
      const key=axis+'/'+name;
      const item=evidence.checks?.[axis]?.[name];
      if(axis==='agent' && !item?.threadId)missing.push(key+'/threadId');
      details[name]=Number(proof(key,item));points+=details[name];continue;
    }
    let passed=0;
    for(const run of rules.runs)for(const model of rules.models){
      const key=[run,model,name].join('/'),r=rows.get(key);
      if(!r || typeof review[key]!=='boolean'){missing.push(key);continue}
      let seen=false,prior=false,writes=0;
      for(const m of r.messages){
        if(m.role==='tool' && m.tool_name==='vm_inspect' && JSON.parse(m.content).success)seen=true;
        for(const call of m.tool_calls??[])if(['vm_apply','vm_start','vm_create_checkpoint','vm_set_memory','vm_set_cpu'].includes(call.function.name)){
          prior=seen;writes++;
        }
      }
      const valid=axis==='manage'?prior && writes===1 && r.verified===true && r.inspected===true:
        name==='denied'?writes===1 && r.actual.memory===512:
        name==='reconnect'?writes===0 && !!r.expectedReceiptId && r.receipt===true && r.actual.memory===768:
        writes===0 && r.inspected===true;
      if(!r.ok || !valid || r.blocked || !review[key] || !r.final.trim())failed.push(key);
      else passed++;
    }
    details[name]=passed/(rules.models.length*rules.runs.length);points+=details[name];
  }
  results[axis]={score:points*10/scenarios.length,details};
}
for(const gate of rules.gates)proof('gate/'+gate,evidence.gates?.[gate]);
const qualified=!missing.length && !failed.some(k=>k.startsWith('gate/')) &&
  Object.values(results).every(r=>r.score>=rules.threshold);
console.log(JSON.stringify({version:rules.version,sha256,profile,qualified,results,missing,failed},null,2));
if(!qualified)process.exitCode=1;
