// Actual MCP server/client with a scripted model, isolated SQLite conversations and a SELECT-only DB login.
const assert=require('node:assert/strict');
const {spawn}=require('node:child_process'),{once}=require('node:events');
const {createServer}=require('node:http');
const {mkdtemp,rm}=require('node:fs/promises');
const {tmpdir}=require('node:os'),path=require('node:path');
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const tool=(name,args={})=>({role:'assistant',content:'',tool_calls:[{id:'call_'+Math.random().toString(16).slice(2),type:'function',function:{name,arguments:typeof args==='string'?args:JSON.stringify(args)}}]});
const answer=content=>({role:'assistant',content});
(async()=>{
 const state=await mkdtemp(path.join(tmpdir(),'m3-tools-'));
 let responses=[],requests=[],child;
 const model=createServer(async(req,res)=>{
  let body='';for await(const chunk of req)body+=chunk;
  const request=JSON.parse(body);requests.push(request);
  assert.equal(request.tools.length,6);assert.equal(request.parallel_tool_calls,false);
  assert.ok(!body.includes(process.env.IOT_DATA_CONNECTION));
  let reply=responses.shift();
  if(reply==='timeout'){await delay(11000);res.end();return}
  if(reply==='http-error'){res.writeHead(500);res.end();return}
  if(reply&&Object.hasOwn(reply,'envelope')){res.setHeader('Content-Type','application/json');res.end(JSON.stringify(reply.envelope));return}
  if(typeof reply==='function')reply=reply(request);
  res.setHeader('Content-Type','application/json');
  res.end(JSON.stringify({choices:[{finish_reason:reply?.tool_calls?'tool_calls':'stop',message:reply||answer('Done')}]}));
 });
 await new Promise(r=>model.listen(0,'127.0.0.1',r));
 const probe=createServer();await new Promise(r=>probe.listen(0,'127.0.0.1',r));
 const url='http://127.0.0.1:'+probe.address().port;await new Promise(r=>probe.close(r));
 async function start(){
  child=spawn('dotnet',[path.resolve('logs/m3-checks/Diagnostics.Lab.dll'),'--Lab:State',state,
   '--Lab:Url',url,'--Lab:LocalTelemetry','true','--Lab:ModelProvider','local','--Lab:PumpMonitor','false',
   '--Lab:ModelUrl','http://127.0.0.1:'+model.address().port,'--Lab:McpServerPath',path.resolve('logs/m3-checks/IoT.McpServer.dll'),
   '--Lab:TurnTimeoutSeconds','10'],{stdio:'ignore',env:{...process.env,Lab__Historian:process.env.IOT_DATA_CONNECTION}});
  for(let i=0;i<100;i++){try{if((await fetch(url+'/api/runs')).ok)return}catch{}await delay(100)}
  throw Error('Test host failed to start');
 }
 async function stop(){if(child&&child.exitCode===null){const exit=once(child,'exit');child.kill();await exit}}
 async function api(route,body){
  const r=await fetch(url+'/api/'+route,body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{});
  return {status:r.status,data:await r.json()};
 }
 const create=async()=>(await api('chats',{run:0,minute:0})).data.id;
 const ask=(id,text)=>api('chats/'+id+'/messages',{text});
 const details=async id=>(await api('chats/'+id)).data;
 try{
  await start();
  const intro=await create();
  const name="I'm the IoT assistant in Aarij's Diagnostics Lab.";
  responses=[request=>{
   assert.equal(request.tool_choice,'auto');
   return answer('IDENTITY');
  }];
  const introduction=await ask(intro,'whats your name');
  assert.equal(introduction.status,200);
  assert.equal(introduction.data.answer,name);
  assert.deepEqual((await details(intro)).evidence[0].tools,[]);
  responses=[request=>{
   assert.ok(request.messages.some(message=>message.role==='assistant'&&message.content===name));
   return answer('CAPABILITIES');
  }];
  assert.match((await ask(intro,'What can you help me with?')).data.answer,/device status/);
  responses=[answer('Pump-01 is running at 99999 °C.')];
  const ungrounded=await ask(await create(),'Is Pump-01 running?');
  assert.equal(ungrounded.status,200);
  assert.match(ungrounded.data.answer,/No verified data/);
  assert.ok(!ungrounded.data.answer.includes('99999'));
  const id=await create();
  responses=[tool('get_device_status'),p=>{
   const result=JSON.parse(p.messages.at(-1).content);assert.equal(result.registeredCount,4);
   return answer('Four devices registered. '+result.reportingCount+' reporting.');
  }];
  const reporting=await ask(id,'Which devices are reporting?');
  assert.equal(reporting.status,200);
  assert.ok(reporting.data.answer.includes('Tank-01: reporting; running state not measured.'));
  let thread=await details(id);assert.equal(thread.evidence[0].tools[0].name,'get_device_status');
  responses=[tool('get_metric_summary',{device:'Pump-01',metric:'Temperature',minutes:10}),p=>{
   const result=JSON.parse(p.messages.at(-1).content);assert.equal(result.device,'Pump-01');
   return answer('Average temperature: '+result.average+' '+result.unit);
  }];
  assert.equal((await ask(id,'Average pump temperature?')).status,200);
  responses=[p=>{
   assert.ok(p.messages.some(m=>m.role==='tool'&&m.content.includes('"average"')),'Prior complete tool result retained');
   for(const m of p.messages.filter(m=>m.tool_calls))
    for(const c of m.tool_calls)assert.ok(p.messages.some(r=>r.tool_call_id===c.id),'No orphaned tool call');
   return tool('get_metric_summary',{device:'Pump-02',metric:'Temperature',minutes:10});
  },answer('Follow-up answered.')];
  assert.equal((await ask(id,'And Pump-02?')).status,200);
  thread=await details(id);
  const firstWindow=JSON.parse(thread.evidence[1].tools[0].result).window;
  assert.deepEqual(JSON.parse(thread.evidence[2].tools[0].result).window,firstWindow);
  responses=[tool('get_metric_summary',{device:'Pump-02',metric:'Temperature',minutes:10,refresh:true}),answer('New window')];
  assert.equal((await ask(id,'Refresh the time window')).status,200);
  thread=await details(id);
  assert.ok(JSON.parse(thread.evidence[3].tools[0].result).window.toUtc>firstWindow.toUtc);
  await stop();await start();assert.equal((await details(id)).evidence.length,4);
  const mixed=await create();
  responses=[tool('get_metric_summary',{device:'Pump-01',metric:'Temperature',minutes:10}),
   tool('get_device_status'),p=>{
    const result=JSON.parse(p.messages.find(m=>m.role==='tool').content);
    return answer('Average temperature: '+result.average+' '+result.unit+'; device status is in the evidence.');
   }];
  const combined=(await ask(mixed,'Average temperature and reporting devices?')).data.answer;
  assert.ok(combined.includes('Average:')&&combined.includes('registered devices;'));
  // The small model can misstate correct results. All six tool schemas must preserve facts.
  for(const [name,args,check] of [
   ['list_devices',{},(text,data)=>{assert.ok(text.includes(data.registeredCount+' registered'));for(const d of data.devices)assert.ok(text.includes(d.id))}],
   ['get_latest_readings',{device:'Pump-01',metric:'Temperature'},(text,data)=>{assert.ok(text.includes(String(data.readings[0].value)));assert.ok(text.includes(data.readings[0].unit))}],
   ['get_metric_history',{device:'Pump-01',metric:'Temperature',limit:1},(text,data)=>{assert.ok(text.includes(data.window.fromUtc));assert.ok(text.includes('truncated'))}],
   ['compare_devices',{devices:['Pump-01','Pump-02'],metric:'Temperature'},(text,data)=>{for(const row of data.results)assert.ok(text.includes('Average: '+row.average))}]
  ]){
   const facts=await create();responses=[tool(name,args),answer('All devices stopped. Average is 99999. Wrong model prose.')];
   const rendered=await ask(facts,'Read evidence');assert.equal(rendered.status,200);
   const data=JSON.parse((await details(facts)).evidence[0].tools[0].result);
   assert.ok(!rendered.data.answer.includes('Average is 99999.'));check(rendered.data.answer,data);
  }
  responses=[tool('get_metric_summary',{device:'Pump-01',metric:'Temperature',origin:'seed',minutes:1}),answer('Average is 99999')];
  const empty=(await ask(await create(),'Read empty seed period')).data.answer;
  assert.ok(empty.includes('Average: unavailable')&&empty.includes('Valid samples: 0/0'));
  console.log('PASS MCP discovery/invocation, tool results, complete follow-up context and persistence');
  for(const [name,args] of [
   ['stop_device',{}],['get_metric_summary','not json'],
   ['get_metric_summary',{device:'Pump-01',metric:'Temperature',url:'http://untrusted'}],
   ['get_metric_summary',{device:'Pump-01',metric:'Temperature',minutes:'ten'}],
   ['get_metric_summary',{device:'Unknown',metric:'Temperature'}],
   ['get_metric_history',{device:'Pump-01',metric:'Temperature',limit:41}],
   ['get_metric_summary',{device:'Pump-01',metric:'Temperature',origin:'all'}]
  ]){
   const bad=await create();responses=[tool(name,args),answer('Unverified answer must not be accepted.')];
   const result=await ask(bad,'Read data');assert.equal(result.status,200);
   assert.ok(result.data.answer.includes('No verified data'));
   assert.equal((await details(bad)).evidence[0].tools[0].error,true);
  }
  const bounded=await create();
  responses=Array.from({length:7},()=>tool('get_latest_readings',{device:'Pump-01',metric:'Temperature'}));
  assert.ok((await ask(bounded,'Keep looking')).data.answer.includes('tool-call limit'));
  assert.equal((await details(bounded)).evidence[0].tools.length,6);
  const batch=await create();
  responses=[{role:'assistant',tool_calls:Array.from({length:7},()=>tool('list_devices').tool_calls[0])}];
  assert.ok((await ask(batch,'Too many calls in one response')).data.answer.includes('tool-call limit'));
  const large=await create();responses=Array.from({length:6},()=>tool('get_latest_readings'));
  assert.ok((await ask(large,'Too much evidence')).data.answer.includes('context limit'));
  responses=[tool('list_devices'),answer('Recovered')];
  assert.ok((await ask(bounded,'Try again')).data.answer.includes('registered devices.'));
  const timed=await create();responses=['timeout'];
  const before=requests.length,waiting=ask(timed,'Slow model');
  for(let i=0;i<100&&requests.length===before;i++)await delay(50);
  assert.ok(requests.length>before,'Slow answer started');
  assert.equal((await ask(timed,'Concurrent answer')).status,409);
  assert.equal((await waiting).status,503);
  responses=['http-error'];assert.equal((await ask(timed,'Unavailable model')).status,503);
  responses=[{role:'assistant',content:123}];assert.equal((await ask(timed,'Malformed model response')).status,503);
  for(const envelope of [null,[],{choices:[[]]},{choices:[{finish_reason:123,message:answer('x')}]},
   {choices:[{message:{role:'assistant',tool_calls:[123]}}]}]){
   responses=[{envelope}];assert.equal((await ask(timed,'Malformed envelope')).status,503);
  }
  const duplicate=tool('get_device_status');
  responses=[{role:'assistant',tool_calls:[duplicate.tool_calls[0],duplicate.tool_calls[0]]}];
  assert.equal((await ask(timed,'Duplicate call IDs')).status,503);
  responses=[tool('list_devices'),answer('Recovered')];assert.equal((await ask(timed,'Retry')).status,200);
  console.log('PASS invalid JSON/arguments, unknown/write tools, query bounds, six-call limit, timeout/model failure and recovery');
 }finally{
  await stop();await new Promise(r=>model.close(r));
  assert.ok(path.resolve(state).startsWith(path.join(path.resolve(tmpdir()),'m3-tools-')));
  await rm(state,{recursive:true,force:true});
 }
})().catch(e=>{console.error(e);process.exitCode=1});
