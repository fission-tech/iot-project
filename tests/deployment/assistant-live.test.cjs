// Acceptance checks with a real model. Temporarily stops Pump-01, then restores its controls.
// The model writes the answers, so these checks look for the right numbers and names, not for fixed sentences.
// Set IOT_QUESTION_PAUSE_MS, for example 60000, to stay within a free cloud quota.
const assert=require('node:assert/strict');
const base=(process.env.IOT_ASSISTANT_URL || 'http://127.0.0.1:5400')+'/api';
const sim='http://127.0.0.1:15320/api/simulation';
const pause=Number(process.env.IOT_QUESTION_PAUSE_MS||0);
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function api(url,method='GET',body){
 const r=await fetch(url,{method,headers:{'Content-Type':'application/json'},body:body?JSON.stringify(body):undefined,signal:AbortSignal.timeout(130000)});
 const text=await r.text();assert.ok(r.ok,url+' '+r.status+' '+text);
 return text?JSON.parse(text):null;
}
// Models sometimes write a non-breaking hyphen in a device name.
const names=(text,device)=>text.replace(/[\u2010-\u2012]/g,'-').includes(device);
async function chat(){return (await api(base+'/chats','POST',{run:0,minute:0})).id}
let asked=0;
async function ask(id,text,expected){
 if(asked++&&pause)await delay(pause);
 const answer=(await api(base+'/chats/'+id+'/messages','POST',{text})).answer;
 const thread=await api(base+'/chats/'+id);
 const calls=thread.evidence.at(-1).tools;
 if(expected)assert.ok(calls.some(c=>c.name===expected&&!c.error),expected+' not used: '+JSON.stringify(calls.map(c=>c.name)));
 console.log(text+'\n'+answer+'\nTools: '+calls.map(c=>c.name).join(','));
 return {answer,calls};
}
function summary(calls){return JSON.parse(calls.find(c=>c.name==='get_metric_summary'&&!c.error).result)}
function hasNumber(text,value){
 return (text.replace(/[\u2010-\u2012\u2212]/g,'-').match(/-?\d+(?:\.\d+)?/g)||[]).map(Number).some(n=>Math.abs(n-value)<0.11);
}
(async()=>{
 const reporting=await ask(await chat(),'Which devices are reporting?','get_device_status');
 for(const id of ['Pump-01','Pump-02','Motor-01','Tank-01','Weather-01'])assert.ok(names(reporting.answer,id),'Missing '+id);
 const id=await chat();
 const first=await ask(id,'What was the average temperature of Pump-01 in the last 10 minutes?','get_metric_summary');
 const data=summary(first.calls);assert.equal(data.device,'Pump-01');assert.equal(data.window.origin,'mqtt');
 assert.ok(hasNumber(first.answer,data.average),'Average does not match tool result');
 const independent=await api(base+'/data/summary?'+new URLSearchParams({device:'Pump-01',metric:'Temperature',origin:'mqtt',from:data.window.fromUtc,to:data.window.toUtc}));
 assert.ok(Math.abs(independent.average-data.average)<0.001);
 const follow=await ask(id,'And Pump-02?','get_metric_summary');
 const other=summary(follow.calls);assert.equal(other.device,'Pump-02');assert.equal(other.window.origin,'mqtt');
 assert.equal(other.window.fromUtc,data.window.fromUtc);assert.equal(other.window.toUtc,data.window.toUtc);
 assert.ok(hasNumber(follow.answer,other.average),'Follow-up average mismatch');
 const compared=await ask(await chat(),'Compare Pump-01 and Pump-02 average temperature in the last 10 minutes.','compare_devices');
 const comparison=JSON.parse(compared.calls.find(c=>c.name==='compare_devices').result);
 assert.equal(comparison.results.length,2);
 for(const row of comparison.results)assert.ok(names(compared.answer,row.device)&&hasNumber(compared.answer,row.average),'Comparison average mismatch for '+row.device);
 const initial=(await api(sim)).find(d=>d.id==='Pump-01').settings;
 try{
  await api(sim+'/Pump-01','PUT',{...initial,running:false,scenario:'normal'});
  for(let i=0;i<35;i++){
   const {readings:rows}=await api(base+'/data/latest');
   if(rows.some(r=>r.device==='Pump-01'&&r.metric==='Running'&&r.value===0&&!r.stale))break;
   await delay(1000);
  }
  const stopped=await ask(await chat(),'Is Pump-01 running or stopped? Is it reporting?','get_device_status');
  assert.ok(/stopped|not running/i.test(stopped.answer));
  assert.ok(/report/i.test(stopped.answer));
 }finally{await api(sim+'/Pump-01','PUT',initial)}
 const unknown=await ask(await chat(),'What is the average temperature of Unknown-99 in the last 10 minutes?');
 assert.ok(/unknown device|not (?:a )?registered|not found|no .*device|doesn.t exist|does not exist|isn.t registered|unavailable|no verified data/i.test(unknown.answer));
 assert.ok(!/Average: [\d.-]+/.test(unknown.answer),'Unknown device must not get a fabricated average');
 const inventory=await ask(await chat(),'List all registered devices and their available metrics.','list_devices');
 for(const device of ['Pump-01','Pump-02','Motor-01','Tank-01','Weather-01'])assert.ok(names(inventory.answer,device),'Missing '+device);
 const latest=await ask(await chat(),'What is Tank-01 latest Level reading?','get_latest_readings');
 const reading=JSON.parse(latest.calls.find(c=>c.name==='get_latest_readings'&&!c.error).result).readings[0];
 assert.equal(reading.device,'Tank-01');assert.equal(reading.metric,'Level');
 assert.ok(hasNumber(latest.answer,reading.value));
 const history=await ask(await chat(),'Show 3 individual Temperature observations for Pump-02 from the last 10 minutes.','get_metric_history');
 const series=JSON.parse(history.calls.find(c=>c.name==='get_metric_history'&&!c.error).result);
 assert.equal(series.device,'Pump-02');assert.equal(series.observations.length,3);
 for(const row of series.observations)assert.ok(hasNumber(history.answer,row.value),'Missing observation '+row.value);
 console.log('PASS real model six-tool selection, SQL-verified averages, same-window follow-up, comparison, stopped/reporting, unknown device, latest and history.');
})().catch(e=>{console.error(e);process.exitCode=1});
