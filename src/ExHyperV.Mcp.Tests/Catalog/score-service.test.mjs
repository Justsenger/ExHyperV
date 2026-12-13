// Opt-in checks against a local, complete acceptance record. Never launches the MCP executable.
import test from 'node:test';
import assert from 'node:assert/strict';
import {spawnSync} from 'node:child_process';
import {fileURLToPath} from 'node:url';
import {tmpdir} from 'node:os';
import {resolve,join,dirname} from 'node:path';
import {mkdtempSync,mkdirSync,copyFileSync,readFileSync,writeFileSync,rmSync,readdirSync,existsSync} from 'node:fs';
const input=process.env.EXHYPERV_SERVICE_RECORD;
const score=fileURLToPath(new URL('score-service.mjs',import.meta.url));
test('Service evidence rejects mixed identities, missing readbacks and unconfirmed approvals',{skip:!input},t=>{
  const source=resolve(input);
  const root=mkdtempSync(join(tmpdir(),'mcp-product-test-'));
  t.after(()=>rmSync(root,{recursive:true,force:true}));
  const zip=readdirSync(source).find(n=>n.endsWith('win-x64.zip'));
  const files=[zip,'search.jsonl','package/ExHyperV.Mcp.exe','verified/ExHyperV.Mcp.exe','first.jsonl','first.err','accept.log',
    'accept.err','build.log','test-results.log','cases.json','service-audit.json','write-scope.json','strong/session.json',
    'approval/trial.json','strong/trial.json','strong/trace.jsonl','approval/trace.jsonl',
    ...readdirSync(join(source,'schemas')).map(f=>'schemas/'+f),
    ...['named','guided'].flatMap(m=>['lab.json','peer.json','checks.jsonl','calls.jsonl','cleanup.json'].map(f=>'service-'+m+'/'+f))];
  if(existsSync(join(source,'independent-service.md')))files.push('independent-service.md');
  for(const file of files){
    const target=join(root,file);
    mkdirSync(dirname(target),{recursive:true});
    copyFileSync(join(source,file),target);
  }
  const run=()=>spawnSync(process.execPath,[score,root,zip],{encoding:'utf8',timeout:60000});
  const result=run();
  assert(result.stdout,result.stderr);
  const baseline=JSON.parse(result.stdout);
  assert(Object.values(baseline.scores).every(v=>v===10));
  function tamper(file,change){
    const path=join(root,file),old=readFileSync(path,'utf8');
    try{
      const rows=old.trim().split(/\r?\n/).map(JSON.parse);
      change(rows);
      writeFileSync(path,rows.map(v=>JSON.stringify(v)).join('\n')+'\n');
      const changed=run();
      assert.equal(changed.status,1,changed.stderr);
      return changed;
    }finally{writeFileSync(path,old)}
  }
  const language=tamper('search.jsonl',rows=>{rows.pop()});
  assert.equal(JSON.parse(language.stdout).details.core.search,false);
  const unapproved=tamper('approval/trace.jsonl',rows=>{rows.find(v=>v.approval==='allow').interactive=false});
  assert.equal(JSON.parse(unapproved.stdout).details.recovery.approval,false);
  const changed=tamper('service-guided/calls.jsonl',rows=>{
    const i=rows.findIndex(v=>v.tool==='vm_apply'&&v.data?.readback?.startupMiB===768);
    rows[i+2].data.values.count=4;
  });
  assert.equal(JSON.parse(changed.stdout).details.manage.memory,false);
  const missing=tamper('service-named/calls.jsonl',rows=>{rows.splice(rows.findIndex(v=>v.tool==='vm_start')+1,1)});
  assert.equal(JSON.parse(missing.stdout).details.manage.start,false);
  const mixed=tamper('service-guided/checks.jsonl',rows=>{rows[0].sha256='another package'});
  assert.match(mixed.stderr,/AssertionError/);
});
