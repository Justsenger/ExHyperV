// Run with node receipt-recovery.mjs <exe>. Synthetic receipts live only in a fresh test directory.
import {spawn,execFileSync} from 'node:child_process';
import {once} from 'node:events';
import {createInterface} from 'node:readline';
import {resolve,join} from 'node:path';
import {tmpdir} from 'node:os';
import {mkdirSync,mkdtempSync,readFileSync,writeFileSync,rmSync} from 'node:fs';
import {createHash} from 'node:crypto';
import assert from 'node:assert/strict';
const exe=resolve(process.argv[2]);
const hash=value=>createHash('sha256').update(value).digest('hex');
const sha256=hash(readFileSync(exe));
for(const language of ['en','zh-CN']){
  const root=mkdtempSync(join(tmpdir(),'ExHV-receipts-'));
  const folder=join(root,'requests');
  const sid=execFileSync('whoami.exe',['/user','/fo','csv','/nh'],{encoding:'utf8'}).match(/S-1-[0-9-]+/i)[0];
  execFileSync('icacls.exe',[root,'/inheritance:r','/grant:r','*'+sid+':(OI)(CI)F',
    '*S-1-5-18:(OI)(CI)F','*S-1-5-32-544:(OI)(CI)F']);
  mkdirSync(folder);
  const file=key=>join(folder,hash(key)+'.json');
  const owner=spawn(process.execPath,['-e','process.stdin.resume()'],{stdio:['pipe','ignore','inherit']});
  const child=spawn(exe,['--access','read','--lang',language],{
    stdio:['pipe','pipe','inherit'],env:{...process.env,EXHYPERV_MCP_STATE_DIRECTORY:root}});
  const closed=Promise.all([once(child,'close'),once(owner,'close')]);
  const timer=setTimeout(()=>{child.kill();owner.kill()},30000);
  const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
  let id=0;
  async function rpc(method,params){
    child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:++id,method,params})+'\n');
    for(;;){
      const line=await lines.next();
      assert(!line.done);
      const message=JSON.parse(line.value);
      if(message.id===id){assert(!message.error);return message.result}
    }
  }
  async function lookup(lookupKey){
    const reply=await rpc('tools/call',{name:'server_requests',arguments:{lookupKey}});
    return reply.structuredContent;
  }
  try{
    const exited=once(owner,'exit');
    const original=JSON.stringify({Id:hash('pending'),Fingerprint:hash('arguments'),Tool:'vm_power',
      State:'Running',StartedAt:new Date().toISOString(),OwnerProcess:String(owner.pid)});
    writeFileSync(file('pending'),original);
    await rpc('initialize',{protocolVersion:'2025-03-26',capabilities:{},clientInfo:{name:'receipt-test',version:'1'}});
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
    const pending=await lookup('pending');
    assert(pending.success,JSON.stringify(pending));
    const before=pending.data.entries[0];
    assert.equal(before.nextAction,'waitAndCheckReceipt');
    owner.stdin.end();
    await exited;
    const after=(await lookup('pending')).data.entries[0];
    assert.equal(after.id,before.id);
    assert.equal(after.state,'RequiresVerification');
    assert.equal(after.nextAction,'verifyBeforeAnyNewRequest');
    assert(after.needsVerification && after.retryAllowed===false);
    assert.equal(readFileSync(file('pending'),'utf8'),original);
    assert.equal((await lookup('absent')).data.total,0);
    for(const bytes of ['','{','null','{}',original]){
      writeFileSync(file('broken'),bytes);
      const result=await lookup('broken');
      assert.equal(result.success,false);
      assert.equal(result.error.kind,'OutcomeUnknown');
      assert.equal(readFileSync(file('broken'),'utf8'),bytes);
    }
    console.log(JSON.stringify({sha256,language,before,after,absent:0,damaged:5}));
  }finally{
    owner.stdin.end();
    child.stdin.end();
    await closed;
    clearTimeout(timer);
    rmSync(root,{recursive:true,force:true});
  }
}
