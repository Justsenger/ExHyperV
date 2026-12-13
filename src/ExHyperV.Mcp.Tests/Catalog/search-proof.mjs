import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {resolve} from 'node:path';
import {readFileSync} from 'node:fs';
import {createHash} from 'node:crypto';
import assert from 'node:assert/strict';
const exe=resolve(process.argv[2]);
const sha256=createHash('sha256').update(readFileSync(exe)).digest('hex');
for(const language of ['en','zh-CN']){
  const child=spawn(exe,['--access','read','--loading','all','--lang',language],{stdio:['pipe','pipe','inherit']});
  const timer=setTimeout(()=>child.kill(),90000);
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
  try{
    await rpc('initialize',{protocolVersion:'2025-03-26',capabilities:{},clientInfo:{name:'catalog-search',version:'2'}});
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
    for(const search of ['VM memory','虚拟机 内存','GetVmMemorySettingsAsync']){
      const result=await rpc('tools/call',{name:'core_api_list',arguments:{search,limit:5}});
      const {success,data}=result.structuredContent;
      assert(success && data.entries.length<=5 && data.entries.every(v=>v.readOnly));
      const match=data.entries.find(v=>v.name==='GetVmMemorySettingsAsync');
      assert(match?.requiredArguments.includes('vmId') && match.invokeTool==='core_api_query' && match.recommendedTool==='vm_memory_get');
      console.log(JSON.stringify({sha256,language,search,entries:data.entries}));
    }
  }finally{child.stdin.end();clearTimeout(timer)}
}