import test from 'node:test';
import {spawnSync} from 'node:child_process';
import {mkdtempSync,mkdirSync,writeFileSync,readFileSync,rmSync} from 'node:fs';
import {join} from 'node:path';
import {fileURLToPath} from 'node:url';
import {tmpdir} from 'node:os';
import {createHash} from 'node:crypto';
import assert from 'node:assert/strict';

const rules=JSON.parse(readFileSync(new URL('rubric-v1.json',import.meta.url)));
const scorer=fileURLToPath(new URL('score.mjs',import.meta.url));
test('Reject incomplete, repeated, contradictory and subthreshold evidence',t=>{
  const root=mkdtempSync(join(tmpdir(),'mcp-score-'));
  t.after(()=>rmSync(root,{recursive:true,force:true}));
  const write=(name,data)=>writeFileSync(join(root,name),typeof data==='string'?data:JSON.stringify(data));
  mkdirSync(join(root,'verified'));
  write('verified/ExHyperV.Mcp.exe','fixture');
  const sha256=createHash('sha256').update('fixture').digest('hex');
  const score=()=>spawnSync(process.execPath,[scorer,root],{encoding:'utf8'});
  assert.equal(score().status,1);
  write('trace','fixture');
  const proof={pass:true,contains:'fixture',file:'trace',threadId:'fixture'};
  const pass=names=>Object.fromEntries(names.map(n=>[n,proof]));
  const evidence={sha256,version:rules.version,gates:pass(rules.gates),checks:Object.fromEntries(
    Object.entries(rules.axes).map(([k,v])=>[k,pass(v)]))};
  write('evidence.json',evidence);
  const review={};
  let sample;
  for(const run of rules.runs){
    mkdirSync(join(root,'run'+run));
    const rows=[];
    for(const model of rules.models)for(const task of rules.modelCases){
      const messages=[{role:'tool',tool_name:'vm_inspect',content:'{"success":true}'}];
      const tool={memory:'vm_set_memory',cpu:'vm_set_cpu',create:'vm_create_checkpoint',start:'vm_start',denied:'vm_set_memory'}[task];
      if(tool)messages.push({role:'assistant',tool_calls:[{function:{name:tool}}]});
      rows.push(JSON.stringify({sha256,model,task,messages,ok:true,inspected:true,verified:true,receipt:true,
        expectedReceiptId:'id',actual:{memory:task==='denied'?512:768},final:'fixture'}));
      review[[run,model,task].join('/')]=true;
    }
    sample=rows;
    write('run'+run+'/tasks.jsonl',rows.join('\n'));
  }
  write('review.json',review);
  assert.equal(score().status,0);
  write('run2/tasks.jsonl',[JSON.stringify({...JSON.parse(sample[0]),profile:'guided'}),...sample.slice(1)].join('\n'));
  assert.match(score().stderr,/Mixed or invalid model profiles/);
  write('run2/tasks.jsonl',sample.join('\n'));
  review['1/qwen3.5:0.8b/cpu']=false;
  write('review.json',review);
  assert.equal(score().status,0);
  review['2/qwen3.5:0.8b/cpu']=false;
  write('review.json',review);
  const result=score();
  assert.equal(result.status,1);
  assert.equal(JSON.parse(result.stdout).results.manage.score,9.375);
  delete review['2/qwen3.5:0.8b/cpu'];
  write('review.json',review);
  assert(JSON.parse(score().stdout).missing.includes('2/qwen3.5:0.8b/cpu'));
  write('run2/tasks.jsonl',[...sample,sample[0]].join('\n'));
  assert.match(score().stderr,/Duplicate trial/);
});
