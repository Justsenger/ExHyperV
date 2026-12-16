import {spawnSync,execFileSync} from 'node:child_process';
import {checkGuide,withTools} from './guide-examples.mjs';
import {resolve,join} from 'node:path';
import {readFileSync,readdirSync,writeFileSync,unlinkSync} from 'node:fs';
import {createHash,randomUUID} from 'node:crypto';
import assert from 'node:assert/strict';
const root=resolve(process.argv[2]),target=join(root,'接入 测试 '+randomUUID().slice(0,8));
const zip=readdirSync(root).filter(n=>n.endsWith('win-x64.zip'));
assert.equal(zip.length,1);
execFileSync('powershell.exe',['-NoProfile','-Command','Add-Type -AssemblyName System.IO.Compression.FileSystem; [IO.Compression.ZipFile]::ExtractToDirectory($env:TEST_ZIP,$env:TEST_UNPACK)'],{env:{...process.env,TEST_ZIP:join(root,zip[0]),TEST_UNPACK:target}});
const files=readdirSync(target).sort();
assert.deepEqual(files,['ExHyperV.Mcp.exe','LICENSE','README.md','THIRD-PARTY-NOTICES.txt']);
const hash=p=>createHash('sha256').update(readFileSync(p)).digest('hex');
for(const f of files)assert.equal(hash(join(target,f)),hash(join(root,'verified',f)));
const exe=join(target,files[0]),sha256=hash(exe);
const passed=(test,details={})=>console.log(JSON.stringify({test,sha256,...details}));
passed('archive',{files,zip:hash(join(root,zip[0]))});
const out=(...args)=>execFileSync(exe,args,{encoding:'utf8',timeout:90000});
const get=(...args)=>JSON.parse(out(...args));
const zh=out('--help','--lang','zh-CN'),en=out('--help','--lang','en');
for(const text of [zh,en])for(const flag of ['--doctor','--print-config','--profile','--access','--loading','--vm-allowlist'])assert(text.includes(flag));
passed('help');
assert(zh!==en && zh.includes('只读') && /read.only/i.test(en));passed('locale');
const report=get('--doctor');
assert.deepEqual([report.profile,report.access,report.loading],['full','read','auto']);
assert(report.contractReviewed && report.isReady && report.isAdministrator);passed('doctor',{report});
const config=get('--print-config').mcpServers.exhyperv;
assert.deepEqual(config.args,['--access','read']);
assert.equal(config.command.toLowerCase(),exe.toLowerCase());passed('config',{config,guide:await checkGuide(exe,report)});
const restricted=['--access','manage','--loading','all','--tools','vm_set_memory','--vm-allowlist',randomUUID()];
assert.deepEqual(get('--print-config',...restricted).mcpServers.exhyperv.args,restricted);
assert.deepEqual(get('--doctor',...restricted).tools,['server_requests','vm_inspect','vm_set_memory']);
for(const args of [[...restricted,'--vm-allowlist','Other'],[...restricted,'--tools','vm_set_cpu'],['--access','manage','--read-only'],['--loading','invalid'],['--access','read','--access','manage'],['--print-config','--tools','vm_set_memory'],['--profile','unknown'],['--tools','bad'],['--print-config','--transport','http']]){
  const r=spawnSync(exe,args,{encoding:'utf8',timeout:90000});
  assert(r.status===2 && r.stderr.trim() && !r.stdout.trim());
}
passed('invalid');
async function check(args,empty){
  return withTools(config.command,args,async({rpc,names,elapsed,initializeMs,toolsListMs})=>{
    let discovery;
    if(args.includes('--access')){
      assert.deepEqual(names,report.tools);
      const call=(name,params)=>rpc('tools/call',{name,arguments:params});
      const info=(await call('server_info',{})).structuredContent;
      const serverInfoMs=elapsed();
      assert(info.success);
      assert.deepEqual(info.data.availableTools,names);
      assert.equal(info.data.access,'read');
      assert.equal(info.data.readOnly,true);
      assert(info.data.capabilityCount>names.length);
      const search=async params=>(await call('capability_search',params)).structuredContent.data;
      for(const query of ['memory','内存']){
        const page=await search({query});
        const match=page.entries.find(e=>e.tool==='vm_memory_get');
        assert(match?.inputSchema?.properties.vmId, JSON.stringify(page).slice(0,500));
        assert.equal(match.via,'vm_memory_get');
      }
      const exact=await search({query:'vm_memory_get'});
      assert.equal(exact.via,'vm_memory_get');
      assert(exact.inputSchema.properties.vmId);
      assert.equal((await search({query:'vm_set_memory'})).total,0);
      assert((await search({group:'api',query:'memory'})).page);
      const fallback=await search({query:'GetVmMemorySettingsAsync'});
      assert.equal(fallback.group,'api');
      const shortcut=fallback.page.entries.find(e=>e.recommendedTool==='vm_memory_get');
      assert.equal(shortcut?.via,'vm_memory_get');
      assert(shortcut.inputSchema.properties.vmId);
      assert.equal(names.length,12);
      for(const [query,tool] of [['列出虚拟机','vm_inspect'],['list VMs','vm_inspect'],['list virtual machines','vm_inspect'],
        ['查看内存','vm_memory_get'],['查看虚拟机的内存配置','vm_memory_get'],['show VM RAM','vm_memory_get'],
        ['查询处理器','vm_processor_get'],['快照','vm_checkpoint_list'],['list snapshots','vm_checkpoint_list']]){
        const first=(await search({query})).entries[0];
        assert.deepEqual([first.tool,first.via,first.layout],[tool,tool,'direct'],query);
      }
      assert.equal((await search({query:'core_object_release'})).via,'capability_cleanup');
      assert.equal((await call('capability_query',{tool:'vm_query'})).isError,true);
      assert.equal((await call('capability_cleanup',{tool:'vm_query'})).isError,true);
      const routed=await call('capability_query',{tool:'vm_query_fields'});
      assert(routed.structuredContent.success, JSON.stringify(routed));
      for(const p of [{tool:'vm_set_memory'},{tool:'capability_query'},{tool:'vm_query_fields',arguments:{unknown:true}},{tool:'vm_network_adapters'}, {tool:'vm_query_fields',unexpected:true}])
        assert.equal((await call('capability_query',p)).isError,true);
      for(const p of [{offset:-1},{group:'unknown'},{query:'x'.repeat(161)}])
        assert.equal((await call('capability_search',p)).isError,true);
      discovery={names,capabilityCount:info.data.capabilityCount,initializeMs,toolsListMs,serverInfoMs};
    }else assert.deepEqual(names,report.tools);
    const status=await rpc('tools/call',{name:'host_hyperv_status',arguments:{}});
    assert.equal(status.structuredContent.data.isReady,true);
    const read=await rpc('tools/call',{name:'vm_inspect',arguments:{}});
    assert(read.structuredContent.success);
    if(empty)assert.equal(read.structuredContent.data.total,0);
    return discovery;
  });
}
passed('cold',{discovery:await check(config.args)});passed('path',{exe});
// The local process must ignore configuration belonging to a neighboring app.
const sidecar=join(target,'appsettings.json');
const unrelated='{invalid neighboring application configuration';
writeFileSync(sidecar,unrelated,{flag:'wx'});
try {
  await check([]);await check(['--access','read']);
  assert.equal(readFileSync(sidecar,'utf8'),unrelated);
  passed('default',{ignoredAdjacentConfig:true});
}finally{unlinkSync(sidecar)}
await check(['--vm-allowlist',randomUUID()],true);passed('scope');

for(const [profile,total] of [['full',105],['computer-use',41],['vm-manage',80]]){
  for(const access of ['read','manage']){
    let direct;
    for(const loading of ['all','auto']){
      const args=['--profile',profile,'--access',access,'--loading',loading];
      await withTools(exe,args,async({names,rpc})=>{
        const call=async(name,params={})=>(await rpc('tools/call',{name,arguments:params})).structuredContent.data;
        const info=await call('server_info');
        assert.deepEqual([info.profile,info.access,info.loading,info.readOnly],[profile,access,loading,access==='read']);
        assert.deepEqual(info.availableTools,names);
        if(loading==='all'){
          direct=names;
          if(access==='manage')assert.equal(names.length,total);
          assert.equal(names.includes('vm_power'),access==='manage');
          assert.equal(names.includes('console_connect'),profile!=='vm-manage' && access==='manage');
          assert.equal(names.includes('core_api_list'),profile!=='computer-use');
        }else{
          const found=[];
          while(found.length<direct.length){
            const page=await call('capability_search',{offset:found.length});
            assert.equal(page.total,direct.length);
            assert(page.entries.length);
            for(const item of page.entries){
              assert(names.includes(item.via));
              found.push(item.tool);
            }
          }
          assert.deepEqual(found.sort(),[...direct].sort());
          assert.equal(names.includes('capability_execute'),access==='manage');
        }
        assert.equal(info.capabilityCount,direct.length);
        passed('options',{profile,access,loading,visible:names.length,capabilities:direct.length});
      });
    }
  }
}
