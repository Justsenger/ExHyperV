import {spawn,execFileSync} from 'node:child_process';
import {once} from 'node:events';
import {createInterface} from 'node:readline';
import {dirname,join} from 'node:path';
import {readFileSync} from 'node:fs';
import assert from 'node:assert/strict';

export async function withTools(exe,args,inspect){
  const start=performance.now();
  const elapsed=()=>Math.round(performance.now()-start);
  const child=spawn(exe,args,{cwd:process.env.TEMP,stdio:['pipe','pipe','inherit']});
  const exited=once(child,'exit');
  const lines=createInterface({input:child.stdout})[Symbol.asyncIterator]();
  const timer=setTimeout(()=>child.kill(),120000);
  try{
    let id=0;
    const rpc=async(method,params)=>{
      child.stdin.write(JSON.stringify({jsonrpc:'2.0',id:++id,method,params})+'\n');
      for(;;){const l=await lines.next();assert(!l.done);const r=JSON.parse(l.value);if(r.id===id){assert(!r.error);return r.result}}
    };
    const hello=await rpc('initialize',{protocolVersion:'2025-03-26',capabilities:{},clientInfo:{name:'cold-start',version:'1'}});
    const initializeMs=elapsed();
    child.stdin.write('{"jsonrpc":"2.0","method":"notifications/initialized"}\n');
    const names=(await rpc('tools/list',{})).tools.map(t=>t.name);
    const toolsListMs=elapsed();
    return await inspect({rpc,hello,names,elapsed,initializeMs,toolsListMs});
  }finally{
    child.stdin.end();
    try{const [code]=await exited;assert.equal(code,0,'MCP did not exit cleanly');}
    finally{clearTimeout(timer)}
  }
}

export async function checkGuide(exe,report){
  const guide=readFileSync(join(dirname(exe),'README.md'),'utf8');
  const registrations=guide.split(/\r?\n/).filter(line=>line.startsWith('claude mcp add '));
  assert.equal(registrations.length,4);
  for(const language of ['zh-CN','en'])for(const scope of ['local','user']){
    const line=registrations.find(l=>l.startsWith('claude mcp add --scope '+scope+' exhyperv -- ')&&l.endsWith('--lang '+language+' --access read'));
    assert(line,language+' '+scope);
    if(scope==='local')assert.match(line,/"[A-Z]:\\[^"]+ExHyperV\.Mcp\.exe"/);
    else assert(line.includes('(Resolve-Path .\\ExHyperV.Mcp.exe).Path'));
  }
  // Never run a README as a script. Parse only the documented argument forms
  // and start the known, verified executable. Network examples are checked offline.
  assert.doesNotMatch(guide,/source-only|\\Build\.ps1|\\Test-Mcp\.ps1|In daily mode/);
  const commands=guide.split(/\r?\n/).filter(l=>l.startsWith('.\\ExHyperV.Mcp.exe '));
  const network=commands.filter(l=>l.includes('--transport http'));
  assert.equal(network.length,4);
  for(const line of network)assert.match(line,/--access read --transport http --url http:\/\/(127\.0\.0\.1|0\.0\.0\.0):5188$/);
  const examples=[];
  for(const match of guide.matchAll(/```json\r?\n([\s\S]+?)\r?\n```/g)){
    const entry=JSON.parse(match[1]).mcpServers.exhyperv;
    assert(entry.command.endsWith('\\ExHyperV.Mcp.exe'));
    examples.push(entry.args);
  }
  assert.deepEqual(examples,[['--access','read','--lang','zh-CN'],['--access','read','--lang','en']]);
  const configs=commands.filter(l=>l.includes('--print-config '));
  assert.equal(configs.length,8);
  assert.deepEqual(configs.slice(0,4),configs.slice(4));
  for(const line of configs.slice(0,4)){
    const args=Array.from(line.matchAll(/"([^"]+)"|(\S+)/g),m=>m[1]??m[2]).slice(2);
    assert.equal(args[0],'--access');
    const entry=JSON.parse(execFileSync(exe,['--print-config',...args],{encoding:'utf8',timeout:90000})).mcpServers.exhyperv;
    assert.deepEqual(entry.args,args);
    assert.equal(entry.command.toLowerCase(),exe.toLowerCase());
    examples.push(entry.args);
  }
  const verifiedExamples=[];
  for(const args of examples){
    assert(!args.includes('--transport')&&!args.includes('--url'));
    const result=await withTools(exe,args,async({rpc,hello,names})=>{
        const namesFor=(...extra)=>['server_requests','vm_inspect',...extra].sort();
        if(args.includes('--allowed-iso-paths')){
          assert.deepEqual(names,namesFor('vm_iso_list','vm_iso_mount_files','vm_iso_eject_files'));
        }else if(args.includes('--text-only-vision')){
          assert.deepEqual(names,namesFor('console_connect','console_screenshot','console_disconnect'));
        }else{
          const manage=args.includes('manage');
          assert.deepEqual(names,manage?[...report.tools,'capability_execute'].sort():report.tools);
          const info=(await rpc('tools/call',{name:'server_info',arguments:{}})).structuredContent.data;
          assert.equal(info.readOnly,!manage);
          assert.equal(info.vmScopeRestricted,args.includes('--vm-allowlist'));
          const prompts=hello.capabilities.prompts?(await rpc('prompts/list',{})).prompts.map(p=>p.name).sort():[];
          assert.deepEqual(prompts,manage?['computer_use_workflow','gpu_pv_setup','safe_system_change','serial_troubleshoot']:[]);
          const resources=(await rpc('resources/list',{})).resources.map(r=>r.uri).sort();
          assert.deepEqual(resources,['exhyperv://core/api','exhyperv://core/coverage']);
          return {names,prompts,resources};
        }
        return {names};
    });
    verifiedExamples.push({args,...result});
  }
  assert(verifiedExamples.some(v=>v.names.includes('console_screenshot')));
  assert(verifiedExamples.some(v=>v.names.includes('vm_iso_mount_files')));
  assert(verifiedExamples.some(v=>v.names.includes('capability_execute')));
  return {examples:verifiedExamples,networkCommandsChecked:network.length};
}
