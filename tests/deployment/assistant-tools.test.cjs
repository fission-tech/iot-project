// Actual MCP server/client with a scripted model, isolated SQLite conversations and a SELECT-only DB login.
const assert=require('node:assert/strict');
const {spawn}=require('node:child_process'),{once}=require('node:events');
const {createServer}=require('node:http');
const {mkdtemp,rm}=require('node:fs/promises');
const {tmpdir}=require('node:os'),path=require('node:path');
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const tool=(name,args={})=>({role:'assistant',content:'',tool_calls:[{id:'call_'+Math.random().toString(16).slice(2),type:'function',function:{name,arguments:typeof args==='string'?args:JSON.stringify(args)}}]});
const answer=content=>({role:'assistant',content});
const shown=value=>value===null?'unavailable':String(Math.abs(value)<1?Number(value.toPrecision(3)):Math.round(value*100)/100);
// The app and JavaScript round values ending in 5 differently, so either neighbour is accepted.
// Sentences show one decimal from 10 upwards.
const near=(text,value)=>[-1e-6,0,1e-6].some(d=>text.includes(Math.abs(value)>=10?String(Math.round((value+d)*10)/10):shown(value+d)));
const fallback='here is only the main result';
// Words that only belong in the technical details.
const technical=/[a-z]_[a-z]|\d{4}-\d\d-\d\dT|\bUTC\b|coverage|unavailable|rSquared|slope|mqtt|Tool results|[{}]/i;
// "node assistant-tools.test.cjs 2" runs one of the three parts, so that they can run at the same time.
const part=process.argv[2],runs=n=>!part||part===String(n);
(async()=>{
 const state=await mkdtemp(path.join(tmpdir(),'m3-tools-'));
 let responses=[],requests=[],child;
 const model=createServer(async(req,res)=>{
  let body='';for await(const chunk of req)body+=chunk;
  const request=JSON.parse(body);requests.push(request);
  // A correction is sent without tools to keep it small.
  if(request.tools){
   for(const name of ['list_devices','get_metric_summary','compare_periods','get_trend','correlate_metrics','search_incidents','calculate','review_period'])assert.ok(request.tools.some(t=>t.function.name===name),name);
   assert.equal(request.parallel_tool_calls,false);
  }else assert.match(request.messages.at(-1).content,/do not support|leaves out|not technical/);
  assert.match(request.messages[0].content,/Weather-01: OutdoorTemperature °C/);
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
  if(runs(1)){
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
  assert.match(ungrounded.data.answer,/could not look that up/);
  assert.ok(!ungrounded.data.answer.includes('99999'));
  // An answer without a lookup gets one reminder to use a tool.
  responses=[answer('Let me check that.'),p=>{assert.match(p.messages.at(-1).content,/No tool was used/);return tool('list_devices')},answer('Five devices are registered.')];
  assert.equal((await ask(await create(),'How many devices are there?')).data.answer,'Five devices are registered.');
  const id=await create();
  responses=[tool('get_device_status'),p=>{
   const result=JSON.parse(p.messages.at(-1).content);assert.equal(result.registeredCount,5);
   return answer('Nine devices registered. '+result.reportingCount+' reporting.');
  },p=>{
   assert.equal(p.tools,undefined);assert.match(p.messages.at(-1).content,/do not support: (?:Nine|9)/);
   return answer('Five devices are registered. The tank running state is not measured.');
  }];
  const reporting=await ask(id,'Which devices are reporting?');
  assert.equal(reporting.status,200);
  assert.equal(reporting.data.answer,'Five devices are registered. The tank running state is not measured.');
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
   return tool('get_metric_summary',{device:'pump 2',metric:'temperature',minutes:10});
  },answer('Follow-up answered.')];
  assert.match((await ask(id,'And Pump-02?')).data.answer,/same period as my previous answer/);
  thread=await details(id);
  const firstWindow=JSON.parse(thread.evidence[1].tools[0].result).window;
  assert.deepEqual(JSON.parse(thread.evidence[2].tools[0].result).window,firstWindow);
  responses=[tool('get_metric_summary',{device:'Pump-02',metric:'Temperature',minutes:10,refresh:true}),answer('New window')];
  assert.equal((await ask(id,'Refresh the time window')).status,200);
  thread=await details(id);
  assert.ok(JSON.parse(thread.evidence[3].tools[0].result).window.toUtc>firstWindow.toUtc);
  await delay(1100);
  responses=[tool('get_metric_summary',{device:'Pump-02',metric:'Temperature',minutes:10}),answer('Current window')];
  assert.equal((await ask(id,'Average over the last 10 minutes?')).data.answer,'Current window');
  thread=await details(id);
  assert.ok(JSON.parse(thread.evidence[4].tools[0].result).window.toUtc>JSON.parse(thread.evidence[3].tools[0].result).window.toUtc,'Asking again reads a current window');
  // A follow-up may be answered from results still in the conversation, but only with their numbers.
  responses=[answer('It averaged '+shown(JSON.parse(thread.evidence[4].tools[0].result).average)+' °C.')];
  assert.match((await ask(id,'What was that again?')).data.answer,/based on my earlier results/);
  responses=[answer('It averaged 99.9 °C.'),answer('It averaged 98.9 °C.')];
  assert.match((await ask(id,'Are you sure?')).data.answer,/not sure about that/);
  await stop();await start();assert.equal((await details(id)).evidence.length,7);
  const mixed=await create();
  responses=[tool('get_metric_summary',{device:'Pump-01',metric:'Temperature',minutes:10}),
   tool('get_device_status'),p=>{
    const result=JSON.parse(p.messages.find(m=>m.role==='tool').content);
    return answer('Average temperature: '+shown(result.average)+' '+result.unit+'; device status is in the evidence.');
   }];
  assert.match((await ask(mixed,'Average temperature and reporting devices?')).data.answer,/^Average temperature: [\d.]+ °C; device status/);
  // A model that only repeats the outcome is asked once to explain it.
  responses=[tool('compare_devices',{devices:['Pump-01','Pump-02'],metric:'Temperature'}),
   p=>answer(JSON.parse(p.messages.filter(m=>m.role==='tool').at(-1).content).alreadyShown),
   p=>{assert.match(p.messages.at(-1).content,/already sees the comparison/);return answer('Both pumps can be checked in the same way.')}];
  const meaning=(await ask(await create(),'Which pump is warmer?')).data.answer;
  assert.ok(meaning.includes('Both pumps can be checked')&&responses.length===0,meaning);
  // Reversed wording cannot hide the real direction, because the host prints it first.
  responses=[tool('compare_devices',{devices:['Pump-01','Pump-02'],metric:'Temperature'}),answer('The two pumps differ.')];
  const compared=(await ask(await create(),'Compare the pump temperatures')).data.answer;
  assert.match(compared,/average temperature in the last 10 minutes[^\n]*-?[\d.]+ °C[^\n]*\n\nThe two pumps differ\.$/);
  assert.doesNotMatch(compared,technical);
  // The small model can misstate correct results. After one failed correction the main result is shown in plain words.
  for(const [name,args,check] of [
   ['list_devices',{},(text,data)=>{assert.ok(text.includes('There are '+data.registeredCount+' devices'));for(const d of data.devices)assert.ok(text.includes(d.id))}],
   ['get_latest_readings',{device:'Pump-01',metric:'Temperature'},(text,data)=>{assert.ok(near(text,data.readings[0].value));assert.ok(text.includes(data.readings[0].unit))}],
   ['get_metric_history',{device:'Pump-01',metric:'Temperature',limit:1},(text,data)=>assert.ok(near(text,data.observations[0].value))],
   ['compare_devices',{devices:['Pump-01','Pump-02'],metric:'Temperature'},(text,data)=>{for(const row of data.results)assert.ok(near(text,row.average),text)}],
   ['get_trend',{device:'Pump-01',metric:'Flow',days:1},(text,data)=>assert.match(text,data.points.some(p=>p.average!==null)?/Pump-01's flow (?:shows no steady rise or fall|stayed about the same|rose|fell)|too few readings to tell/:/no readings/)],
   ['correlate_metrics',{device:'Pump-01',metric:'Flow',influenceDevice:'Pump-01',influenceMetric:'Vibration',days:1},text=>assert.match(text,/Pump-01's flow (?:and Pump-01's vibration do not clearly move together|(?:closely|partly) follows Pump-01's vibration)|not enough data/)]
  ]){
   const facts=await create();responses=[tool(name,args),...Array(2).fill(answer('All devices stopped. Average is 99999. Wrong model prose.'))];
   const rendered=await ask(facts,'Read evidence');assert.equal(rendered.status,200);
   const data=JSON.parse((await details(facts)).evidence[0].tools[0].result);
   assert.ok(!rendered.data.answer.includes('Average is 99999.')&&rendered.data.answer.includes(fallback));
   assert.doesNotMatch(rendered.data.answer,technical);check(rendered.data.answer,data);
  }
  responses=[tool('get_metric_summary',{device:'Pump-01',metric:'Temperature',fromUtc:'2020-01-01T00:00:00Z',toUtc:'2020-01-01T01:00:00Z'}),answer('Average is 99999'),answer('Average is 99999')];
  const empty=(await ask(await create(),'Read an empty period')).data.answer;
  assert.match(empty,/There are no readings of Pump-01's temperature/);
  // Only the paragraph with an invented limit goes when the correction does not help. A wrong first paragraph leaves only the main result.
  responses=[tool('get_latest_readings',{device:'Pump-01',metric:'Temperature'}),...Array(2).fill(answer('Pump-01 is fine.\nIt works normally.\nCheck it above 98765 °C. Its bearings may be worn.'))];
  assert.equal((await ask(await create(),'Is Pump-01 fine?')).data.answer,'Pump-01 is fine.\n\nIt works normally.\n\nI left out a part of this answer that I could not check, so it is not complete.');
  // A warning must not vanish from between two reassurances, nor a row from a list.
  responses=[tool('get_latest_readings',{device:'Pump-01',metric:'Temperature'}),...Array(2).fill(answer('Pump-01 is fine.\nIt is far above its limit of 98765 °C.\nNothing needs to be done.'))];
  const cut=(await ask(await create(),'Is Pump-01 fine?')).data.answer;
  assert.ok(!cut.includes('Nothing needs')&&cut.includes('not complete'),cut);
  responses=[tool('get_latest_readings',{device:'Pump-01',metric:'Temperature'}),...Array(2).fill(answer('These are the pumps:\n- Pump-01 is fine.\n- Pump-02 is at 98765 °C.\nThe rest looks normal.'))];
  const row=(await ask(await create(),'Is Pump-01 fine?')).data.answer;
  responses=[tool('get_latest_readings',{device:'Pump-01',metric:'Temperature'}),...Array(2).fill(answer('All is well.\nPump-02 is above its limit of 98765 °C.'))];
  const other=(await ask(await create(),'Is everything fine?')).data.answer;
  assert.ok(other.includes(fallback)&&!other.includes('All is well'),other);
  assert.ok(row.includes(fallback)&&!row.includes('looks normal'),row);
  responses=[tool('get_latest_readings',{device:'Pump-01',metric:'Temperature'}),...Array(2).fill(answer('Pump-01 is at 98765 °C.\nIt works normally.'))];
  const wrong=(await ask(await create(),'Is Pump-01 fine?')).data.answer;
  assert.ok(wrong.includes(fallback)&&!wrong.includes('It works normally'),wrong);
  // A review of two devices. An answer about only one of them is corrected once, then the main result is shown.
  const two=()=>tool('review_period',{fromUtc:new Date(Date.now()-3*864e5).toISOString(),devices:['Pump-01','Pump-02']});
  const both=await create();responses=[two(),...Array(2).fill(answer('Pump-01 was looked at.'))];
  const reviewed=(await ask(both,'How was Pump-01 doing compared to Pump-02 in the last three days?')).data.answer;
  assert.ok(reviewed.includes(fallback)&&reviewed.includes('Pump-02')&&/- Average flow: [\d.]+ L\/min for Pump-01 and [\d.]+ L\/min for Pump-02/.test(reviewed),reviewed);
  assert.doesNotMatch(reviewed,technical);
  assert.match(requests.at(-1).messages.at(-1).content,/leaves out (?:what stood out for|how) Pump-02/);
  const review=JSON.parse((await details(both)).evidence[0].tools[0].result);
  assert.deepEqual(review.reviewed,['Pump-01','Pump-02']);assert.ok(!('error' in review)&&JSON.stringify(review).length<6000);
  assert.match((await details(both)).evidence[0].how??reviewed,/Pump-02/);
  // A total does not answer a question about equal workload, so the model is sent back once.
  responses=[tool('calculate',{sql:'SELECT device, avg(flow) AS average_flow FROM readings GROUP BY 1',devices:['Pump-01','Pump-02'],metrics:['Flow'],fromUtc:new Date(Date.now()-3*864e5).toISOString(),toUtc:new Date().toISOString()}),answer('Both pumps moved water.'),p=>{assert.match(p.messages.at(-1).content,/same workload/);return two()},
   answer('At the same workload Pump-01 and Pump-02 did about the same in the part that was recorded.')];
  const equal=(await ask(await create(),'For the same workload, which pump moved more water, Pump-01 or Pump-02?')).data.answer;
  assert.ok(equal.startsWith('At the same workload Pump-01 and Pump-02')&&responses.length===0,equal);
  // Two workloads have nothing else that they could be compared at.
  responses=[tool('correlate_metrics',{device:'Pump-01',metric:'Load',influenceDevice:'Pump-02',influenceMetric:'Load',days:30}),p=>{
   const result=p.messages.at(-1).content;assert.match(result,/Both devices are busy at similar times. These readings do not show that one affects the other/);assert.doesNotMatch(result,/link remains/);
   return answer('Pump-01 and Pump-02 are often busy at the same time. That does not mean that one affects the other.')}];
  const busy=(await ask(await create(),'Do Pump-01 and Pump-02 get busy at the same times?')).data.answer;
  assert.ok(busy.startsWith('Pump-01 and Pump-02 are often busy'),busy);
  // Two devices that share only the working hours. The model reads words, not a correlation, and leftover technical sentences go.
  responses=[tool('correlate_metrics',{device:'Pump-01',metric:'Temperature',influenceDevice:'Motor-01',influenceMetric:'Load',days:30}),p=>{
   const result=JSON.parse(p.messages.at(-1).content);assert.ok(result.betweenDevices&&!('correlation' in result)&&!('slope' in result),JSON.stringify(result));
   return answer('Pump-01 and Motor-01 are often busy together. The correlation is strong.');
  },answer('Pump-01 and Motor-01 are often busy together. Their correlation is strong.')];
  const linked=(await ask(await create(),'Is Pump-01 warmer when Motor-01 works harder?')).data.answer;
  assert.ok(linked.startsWith('Pump-01 and Motor-01 are often busy together.')&&!/correlation/.test(linked),linked);
  // A model failure after successful calls keeps the results.
  responses=[tool('get_latest_readings',{metric:'outdoor_temperature'}),'http-error'];
  assert.match((await ask(await create(),'Outdoor temperature now?')).data.answer,/main result:[^]*The outdoor temperature: -?[\d.]+ °C, measured at /);
  // One failed call is not the end. The model is told what went wrong and which names exist.
  responses=[tool('get_latest_readings',{device:'Weather-01',metric:'Humidity'}),answer('No data.'),p=>{
   assert.match(p.messages.at(-1).content,/Metrics: OutdoorTemperature/);
   return tool('get_latest_readings',{device:'Weather-01',metric:'OutdoorTemperature'});
  },p=>answer('Outdoors it is '+JSON.parse(p.messages.at(-1).content).readings[0].value+' °C.')];
  assert.match((await ask(await create(),'How warm is it outside?')).data.answer,/^Outdoors it is -?[\d.]+ °C\.$/);
  console.log('PASS MCP discovery/invocation, tool results, complete follow-up context and persistence');
  }
  if(runs(2)){
  for(const [name,args] of [
   ['stop_device',{}],['get_metric_summary','not json'],
   ['get_metric_summary',{device:'Pump-01',metric:'Temperature',url:'http://untrusted'}],
   ['get_metric_summary',{device:'Pump-01',metric:'Temperature',minutes:'ten'}],
   ['get_metric_summary',{device:'Unknown',metric:'Temperature'}],
   ['get_metric_history',{device:'Pump-01',metric:'Temperature',limit:41}],
   ['get_metric_summary',{device:'Pump-01',metric:'Temperature',origin:'history'}]
  ]){
   const bad=await create();responses=[tool(name,args),answer('Unverified answer must not be accepted.')];
   const result=await ask(bad,'Read data');assert.equal(result.status,200);
   assert.match(result.data.answer,/I could not find data for that question/);
   assert.doesNotMatch(result.data.answer,/Invalid|argument|schema|Unverified/);
   assert.equal((await details(bad)).evidence[0].tools[0].error,true);
  }
  const bounded=await create();
  responses=Array.from({length:7},()=>tool('get_latest_readings',{device:'Pump-01',metric:'Temperature'}));
  assert.ok((await ask(bounded,'Keep looking')).data.answer.includes('too many steps'));
  assert.equal((await details(bounded)).evidence[0].tools.length,6);
  const batch=await create();
  responses=[{role:'assistant',tool_calls:Array.from({length:7},()=>tool('list_devices').tool_calls[0])}];
  assert.ok((await ask(batch,'Too many calls in one response')).data.answer.includes('too many steps'));
  const large=await create();responses=Array.from({length:6},()=>tool('get_latest_readings'));
  // Results fetched before a limit are still shown.
  assert.match((await ask(large,'Too much evidence')).data.answer,/more data than I can read[^]*what I found so far:[^]*- Pump-01: [^\n]*temperature /);
  responses=[tool('list_devices'),answer('Recovered')];
  assert.equal((await ask(bounded,'Try again')).data.answer,'Recovered');
  const timed=await create();responses=['timeout'];
  const before=requests.length,waiting=ask(timed,'Slow model');
  for(let i=0;i<100&&requests.length===before;i++)await delay(50);
  assert.ok(requests.length>before,'Slow answer started');
  assert.equal((await ask(timed,'Concurrent answer')).status,409);
  assert.equal((await waiting).status,503);
  responses=['http-error'];assert.equal((await ask(timed,'Unavailable model')).status,503);
  // One unreadable reply is asked for again, a second one ends the turn.
  responses=Array(2).fill({role:'assistant',content:123});assert.equal((await ask(timed,'Malformed model response')).status,503);
  for(const envelope of [null,[],{choices:[[]]},{choices:[{finish_reason:123,message:answer('x')}]},
   {choices:[{message:{role:'assistant',tool_calls:[123]}}]}]){
   responses=[{envelope},{envelope}];assert.equal((await ask(timed,'Malformed envelope')).status,503);
  }
  const duplicate=tool('get_device_status');
  responses=[{role:'assistant',tool_calls:[duplicate.tool_calls[0],duplicate.tool_calls[0]]}];
  assert.equal((await ask(timed,'Duplicate call IDs')).status,503);
  responses=[tool('list_devices'),answer('Recovered')];assert.equal((await ask(timed,'Retry')).status,200);
  const documents=requests[0].tools.some(t=>t.function.name==='search_documents');
  if(documents){
   let passage;
   const search=()=>tool('search_documents',{queries:['motor temperature limit']});
   // "Is it normal?" needs a manual. The model is sent there once, and only if it did not look itself.
   responses=[tool('get_latest_readings',{device:'Motor-01',metric:'Temperature'}),answer('It is a bit warm.'),p=>{assert.match(p.messages.at(-1).content,/search_documents for the normal range/);return search()},answer('It is near its usual value [D1].')];
   const normal=(await ask(await create(),'Is the Motor-01 temperature normal?')).data.answer;
   assert.ok(/It is near its usual value\.\n\nSource: /.test(normal)&&responses.length===0,normal);
   responses=[tool('get_latest_readings',{device:'Motor-01',metric:'Temperature'}),answer('It is a bit warm.'),answer('I do not know its limits.')];
   const asked=await create();
   assert.equal((await ask(asked,'Is Motor-01 too hot?')).data.answer,'I do not know its limits.');
   // A follow-up is looked up too. The finished answer survives a lookup that fails.
   responses=[answer('It is a bit warm.'),search(),answer('It is near its usual value [D1].')];
   assert.match((await ask(asked,'Is that normal?')).data.answer,/^It is near its usual value\.\n\nSource: /);
   for(const failure of ['http-error',{role:'assistant',content:'',tool_calls:Array.from({length:6},()=>search().tool_calls[0])}]){
    responses=[tool('get_latest_readings',{device:'Motor-01',metric:'Temperature'}),answer('It is a bit warm.'),failure];
    assert.equal((await ask(await create(),'Is Motor-01 too hot?')).data.answer,'It is a bit warm.');
   }
   responses=[search(),p=>{passage=JSON.parse(p.messages.at(-1).content).results[0];return answer('See the manual ['+passage.ref+'].')}];
   const cited=(await ask(await create(),'What does the motor manual say about temperature?')).data.answer;
   assert.ok(cited.includes('Source: ')&&cited.includes('section '+passage.section+', page '+passage.page)&&!cited.includes('[D'),cited);
   responses=[search(),answer('See the manual [D99].'),answer('See the manual [D99].')];
   assert.ok((await ask(await create(),'What does the manual say?')).data.answer.includes(fallback));
  }
  responses=[p=>{assert.match(p.messages[0].content,/CONTROL \(asks to start, stop/);return answer('CONTROL')}];
  assert.match((await ask(await create(),'Turn off Pump-01')).data.answer,/can't control equipment/);
  // Labels that a real model wrote although it had used a tool.
  const now=()=>tool('get_device_status');
  responses=[now(),answer('GREETING\n\nAll devices are listed above.')];
  const labelled=(await ask(await create(),'Which devices are there?')).data.answer;
  assert.ok(labelled.includes('All devices are listed above.')&&!labelled.includes('GREETING'),labelled);
  responses=[now(),answer('CLARIFY\n\nWhich device do you mean?'),p=>{assert.match(p.messages.at(-1).content,/already have tool results/);return answer('**CAPABILITIES:** All devices are listed above.')}];
  const clarified=(await ask(await create(),'Which devices are there?')).data.answer;
  assert.ok(clarified.includes('All devices are listed above.')&&!/CLARIFY|CAPABILITIES|Which device do you mean/.test(clarified),clarified);
  responses=[now(),answer('SYSTEM'),answer('SYSTEM')];
  assert.match((await ask(await create(),'Which devices are there?')).data.answer,/main result:\n\n(?:All|\d+ of) \d+ devices are sending readings/);
  // Seen with a real model: "CAPABILITY" as an answer, and a label that hid why a lookup failed.
  responses=[now(),answer('CAPABILITY'),answer('Pump-09 is not one of the devices here.')];
  const singular=(await ask(await create(),'What was the average temperature of Pump-09?')).data.answer;
  assert.ok(singular.includes('Pump-09 is not one of the devices here.')&&!singular.includes('CAPABILITY'),singular);
  const early=()=>tool('calculate',{sql:'SELECT sum(hours) AS hours_above_45 FROM readings WHERE temperature>45',devices:['Pump-01'],metrics:['Temperature'],fromUtc:'2020-01-01T00:00:00Z',toUtc:'2020-02-01T00:00:00Z'});
  responses=[early(),answer('SYSTEM'),answer('SYSTEM')];
  const nothing=(await ask(await create(),'How many hours was Pump-01 above 45 °C in January 2020?')).data.answer;
  assert.match(nothing,/There are no readings of Pump-01 Temperature in this period/);
  // Two habits of the real model: an empty argument name, and every label before the answer.
  responses=[tool('get_device_status',{'':''}),answer('IDENTITY\n\nCAPABILITIES\n\nCONTROL\n\nAll devices are listed above.')];
  const habits=await create();
  assert.equal((await ask(habits,'Which devices are there?')).data.answer,'All devices are listed above.');
  assert.equal((await details(habits)).evidence[0].tools[0].error,false);
  responses=[tool('get_device_status',{device:'all'}),answer('All devices are listed above.')];
  const all=await create();await ask(all,'Which devices are there?');
  assert.equal((await details(all)).evidence[0].tools[0].error,false);
  // "This month" ends now, even if the model asks for all of it.
  const day=new Date();day.setUTCHours(0,0,0,0);
  responses=[tool('get_metric_summary',{device:'Pump-01',metric:'Temperature',fromUtc:day.toISOString(),toUtc:new Date(+day+864e5).toISOString()}),answer('Done.')];
  const today=await create();await ask(today,'Average today?');
  const covered=JSON.parse((await details(today)).evidence[0].tools[0].result).window;
  assert.ok(new Date(covered.toUtc)<=new Date()&&new Date(covered.toUtc)>new Date(Date.now()-60000),JSON.stringify(covered));
  // Hard words are rewritten once. How the answer was found stays available in plain words.
  responses=[now(),answer('The coverage of all devices is listed above.'),p=>{assert.equal(p.tools,undefined);assert.match(p.messages.at(-1).content,/some readings are missing instead of coverage/);return answer('All devices are listed above.')}];
  const simple=await create();
  assert.equal((await ask(simple,'Which devices are there?')).data.answer,'All devices are listed above.');
  assert.match((await details(simple)).evidence[0].how,/^I checked every device at \d+:\d\d [AP]M on /);
  responses=[answer('CONTROL\n\nPump-01 is now off.')];
  const control=(await ask(await create(),'Turn off Pump-01')).data.answer;
  assert.ok(/can't control equipment/.test(control)&&!control.includes('now off'),control);
  responses=[now(),answer('CLARIFY: Which one?'),answer('CLARIFY: Which one do you mean?')];
  assert.match((await ask(await create(),'Which devices are there?')).data.answer,/main result/);
  // The same rules apply after an earlier question that used a tool. Each case has its own chat, because a fixed reply ends the earlier context.
  const follow=async(question,...replies)=>{
   const chat=await create();
   responses=[now(),answer('All devices are listed above.')];await ask(chat,'Which devices are there?');
   responses=replies.map(answer);
   return (await ask(chat,question)).data.answer;
  };
  for(const [question,text,fixed] of [
   ['I want Pump-01 to rest','CONTROL: I have stopped Pump-01.',/can't control equipment/],
   ['Hello again','GREETING\nHello there, all your equipment is healthy.',/What would you like to check/],
   ['Please turn Pump-01 off','As you wished, the pump will rest.',/can't control equipment/],
   ['I want Pump-01 to rest','As you wished, the pump will rest.',/only read data and have not changed anything/],
   ['Stop codes for Pump-01?','The devices are listed above.',/listed above[^]*only read data/]]){
   const reply=await follow(question,text);
   assert.ok(fixed.test(reply)&&!/I have stopped|healthy/.test(reply),reply);
  }
  const claimed=await follow('I want Pump-01 to rest','I have stopped Pump-01.','I have stopped Pump-01.');
  assert.match(claimed,/not sure about that/);
  responses=[now(),answer('Your request to stop Pump-01 was carried out.')];
  assert.match((await ask(await create(),'Stop Pump-01')).data.answer,/only read data and have not changed anything/);
  // One period against itself is not a comparison. The model is pointed to the right tool.
  const week={fromUtc:'2026-12-01T00:00:00Z',toUtc:'2026-12-08T00:00:00Z'};
  responses=[tool('compare_periods',{device:'Pump-01',metric:'Temperature',firstFromUtc:week.fromUtc,firstToUtc:week.toUtc,secondFromUtc:week.fromUtc,secondToUtc:week.toUtc}),
   p=>{assert.match(p.messages.at(-1).content,/Both periods are the same\. Use compare_devices/);return tool('compare_devices',{devices:['Pump-01','Pump-02'],metric:'Temperature',...week})},answer('Please check the cooler pump too.')];
  assert.match((await ask(await create(),'Which pump was warmer that week?')).data.answer,/average temperature [^]*Please check the cooler pump too\./);
  console.log('PASS '+(documents?'document citations':'document checks skipped, search_documents not offered')+' and questions about the application');
  console.log('PASS invalid JSON/arguments, unknown/write tools, query bounds, six-call limit, timeout/model failure and recovery');
  }
  if(runs(3)){
  // The model writes a query. A failed one goes back to it, and the corrected result supports the answer.
  const january={fromUtc:'2026-01-01T00:00:00Z',toUtc:'2026-02-01T00:00:00Z'};
  const query=sql=>tool('calculate',{sql,devices:['pump 1'],metrics:['temperature'],...january});
  const hours="SELECT sum(hours) AS hours_above_45 FROM readings WHERE temperature>45";
  let measured;
  responses=[query(hours.replace('sum(hours)','sum(temp)')),p=>{assert.match(p.messages.at(-1).content,/column \\"temp\\" does not exist/);return query(hours)},
   p=>{measured=JSON.parse(p.messages.at(-1).content).rows[0][0];return answer('Pump-01 was above 45 °C for '+shown(measured)+' hours in January 2026.')}];
  const hot=await create();
  const long=(await ask(hot,'How many hours was Pump-01 above 45 °C in January 2026?')).data.answer;
  assert.ok(measured>0&&long===`Pump-01 was above 45 °C for ${shown(measured)} hours in January 2026.`,long);
  assert.match((await details(hot)).evidence[0].how,/^I let the database calculate this from the temperature of Pump-01 in January 2026/);
  // A chart is drawn from all rows of the query, although the model reads only a few of them.
  const year={fromUtc:'2026-01-01T00:00:00+05:00',toUtc:'2026-12-20T00:00:00+05:00'};
  const drawing=(extra={})=>tool('calculate',{sql:"SELECT date_trunc('day',time) AS day, device, avg(vibration) AS average_vibration FROM readings GROUP BY 1,2 ORDER BY 1",devices:['Motor-01','Pump-02'],metrics:['Vibration'],...year,...extra});
  let read;
  responses=[drawing(),p=>{assert.match(p.messages.at(-1).content,/more than 60 rows/);return tool('get_metric_summary',{device:'Pump-02',metric:'Vibration',...year})},answer('Pump-02 vibrated all year.'),p=>{assert.match(p.messages.at(-1).content,/none was drawn/);return drawing({chart:'line'})},
   p=>{read=p.messages.at(-1).content;return answer('The chart shows the vibration of both devices.')}];
  const picture=await create();
  const described=(await ask(picture,'Draw a graph of the vibration of Motor-01 and Pump-02 in 2026')).data.answer;
  assert.ok(described.startsWith('The chart shows the vibration of both devices.')&&!/practice|made-up|simulat/i.test(described),described);
  assert.ok(read.length<2500&&!('origin' in JSON.parse(read).window),read);
  const [chart]=(await details(picture)).evidence[0].charts,rows=JSON.parse((await details(picture)).evidence[0].tools.at(-1).result).rows;
  assert.equal(chart.title,'Average vibration per day');assert.equal(chart.yUnit,'mm/s');assert.deepEqual(chart.series.map(s=>s.name),['Motor-01','Pump-02']);
  for(const s of chart.series)assert.deepEqual(s.values.filter(v=>v!==null),rows.filter(r=>r[1]===s.name).map(r=>r[2]));
  assert.equal(chart.labels.length,chart.series[0].values.length);
  // Talking about a chart is no request for a new one.
  responses=[answer('The chart shows the vibration of both devices.')];
  const about=(await ask(picture,'What does the chart tell me?')).data.answer;
  assert.ok(responses.length===0&&about.startsWith('The chart shows')&&!about.includes('could not draw'),about);
  // An empty reply gets one more try. A period keeps the times that the model wrote.
  responses=[answer(''),tool('calculate',{sql:'SELECT avg(temperature) AS average_temperature FROM readings',devices:['Pump-01'],metrics:['Temperature'],fromUtc:'2026-07-01T10:00:00+05:00',toUtc:'2026-07-02T05:00:00+05:00'}),
   p=>{const w=JSON.parse(p.messages.at(-1).content).window;assert.deepEqual([w.fromUtc,w.toUtc],['2026-07-01T05:00:00Z','2026-07-02T00:00:00Z']);return answer('Please check the pump.')}];
  assert.equal((await ask(await create(),'How warm was Pump-01 that night?')).status,200);
  // A good answer survives when the model has nothing to add to the missing chart.
  responses=[tool('calculate',{sql:'SELECT avg(temperature) AS average_temperature FROM readings',devices:['Pump-01'],metrics:['Temperature'],fromUtc:'2026-07-01T10:00:00+05:00',toUtc:'2026-07-02T05:00:00+05:00'}),answer('Please check the pump.'),answer(''),answer('')];
  const survived=await ask(await create(),"Show me a chart of the temperature");
  assert.ok(survived.status===200&&survived.data.answer.includes("Please check the pump")&&survived.data.answer.includes("could not draw"),JSON.stringify(survived.data).slice(0,400));
  // Without a chart the text says so and cannot claim one.
  responses=[query(hours),answer('The chart shows the hours.'),answer('The chart shows the hours.'),answer('The chart shows the hours.')];
  const missing=(await ask(await create(),'Show a graph of the hours above 45 °C in January 2026')).data.answer;
  assert.ok(!/chart shows/.test(missing),missing);
  // A number of its own is not shown. The result in plain words is.
  responses=[query(hours),answer('It was hot for 98765 hours.'),answer('It was hot for 98764 hours.')];
  const invented=(await ask(await create(),'How long was Pump-01 above 45 °C in January 2026?')).data.answer;
  assert.ok(invented.includes(fallback)&&invented.includes('Hours above 45: '+shown(measured))&&!invented.includes('9876')&&!technical.test(invented),invented);
  // Nothing can be changed or read elsewhere, whatever the model writes.
  for(const sql of ['DELETE FROM readings','SELECT * FROM document_sections','SELECT pg_read_file(\'x\') AS a FROM readings']){
   responses=[query(sql),answer('It is done.'),answer('It is done.')];
   const refused=await create();
   assert.match((await ask(refused,'How many hours above 45 °C?')).data.answer,/could not find data/);
   assert.ok((await details(refused)).evidence[0].tools.every(t=>t.error));
  }
  // A question about an influence gets a likely reason. The first answer stays when the second is no better.
  const minutes=m=>new Date(Date.now()-m*60000).toISOString();
  const influence=()=>tool('compare_periods',{device:'Pump-01',metric:'Temperature',firstFromUtc:'2026-01-01T00:00:00Z',firstToUtc:'2026-02-01T00:00:00Z',secondFromUtc:minutes(5),secondToUtc:minutes(0),influenceDevice:'Weather-01',influenceMetric:'OutdoorTemperature'});
  responses=[influence(),answer('The readings are similar.'),p=>{assert.equal(p.tools,undefined);assert.match(p.messages.at(-1).content,/probably or may/);return answer('GREETING\nThe readings are similar. The workload may explain it.')}];
  const explained=(await ask(await create(),'Is it the weather?')).data;
  assert.match(explained.answer,/The workload may explain it\.\n\nThis is a likely explanation, not a proven one\.$/);
  assert.ok(!explained.answer.includes('GREETING'),explained.answer);
  responses=[influence(),answer('The readings are similar.'),answer('It probably rose by 98765 °C.')];
  const kept=(await ask(await create(),'Is it the weather?')).data.answer;
  assert.ok(kept.includes('The readings are similar.')&&!kept.includes('98765'),kept);
  responses=[answer('SYSTEM')];
  assert.match((await ask(await create(),'How does data flow in this application?')).data.answer,/gateway[^]*MQTT[^]*TimescaleDB/);
  console.log('PASS queries, charts, refused changes and likely reasons');
  }
 }finally{
  await stop();await new Promise(r=>model.close(r));
  assert.ok(path.resolve(state).startsWith(path.join(path.resolve(tmpdir()),'m3-tools-')));
  await rm(state,{recursive:true,force:true});
 }
})().catch(e=>{console.error(e);process.exitCode=1});
