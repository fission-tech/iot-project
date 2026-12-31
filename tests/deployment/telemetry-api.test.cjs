// Read-only checks against the running local assistant, including Data Explorer.
const assert=require('node:assert/strict');
const {chromium}=require('playwright');
const {spawn}=require('node:child_process');
const {once}=require('node:events');
const {createServer}=require('node:http');
const {mkdtemp,rm}=require('node:fs/promises');
const {tmpdir}=require('node:os');
const path=require('node:path');
const assistantUrl=process.env.IOT_ASSISTANT_URL || 'http://127.0.0.1:5400';
const base=assistantUrl+'/api';
async function get(op,params={}){
 const r=await fetch(base+'/data/'+op+'?'+new URLSearchParams(params));
 const text=await r.text();
 return {status:r.status,data:text?JSON.parse(text):null};
}
(async()=>{
 const inventory=await get('devices');
 assert.equal(inventory.status,200);assert.equal(inventory.data.devices.length,5);
 assert.ok(inventory.data.devices.flatMap(d=>d.metrics).every(m=>m.type&&m.id&&Number.isFinite(m.scale)));
 const status=await get('status');assert.equal(status.data.registeredCount,5);
 const latest=await get('latest');assert.equal(latest.data.readings.length,26);
 assert.equal((await get('latest',{device:'Pump-01',metric:'Temperature'})).data.readings.length,1);
 // One day in the first year of the history, and the last days without a hole, whether the lab ran or not.
 const params={device:'Pump-01',metric:'Temperature',from:'2026-03-02T00:00:00Z',to:'2026-03-03T00:00:00Z'};
 const day=await get('history',params);
 assert.equal(day.data.observations.length,96);
 const now=Date.now(),recent=(await get('summary',{...params,from:new Date(now-5*864e5).toISOString(),to:new Date(now-36e5).toISOString()})).data;
 assert.ok(recent.expectedSlots-recent.occupiedSlots<=1,JSON.stringify(recent));
 const values=day.data.observations.filter(r=>r.quality==='good'&&Number.isFinite(r.value)).map(r=>r.value);
 const summary=await get('summary',params);
 assert.equal(summary.status,200);assert.equal(summary.data.validSamples,values.length);
 assert.ok(Math.abs(summary.data.average-values.reduce((a,b)=>a+b,0)/values.length)<1e-8);
 const limited=await get('history',{...params,limit:3});
 assert.equal(limited.data.observations.length,3);assert.equal(limited.data.truncated,true);
 assert.ok((await get('compare',{...params,devices:'Pump-01,Pump-02'})).data.results.length===2);
 const cases=[
 ['history',{...params,limit:501},400],['history',{...params,limit:0},400],
 ['history',{...params,limit:'oops'},400],['summary',{...params,metric:"' OR 1=1 --"},404],
 ['summary',{...params,device:'unknown'},404],
 ['summary',{...params,from:'2020-01-01T00:00:00'},400],
 ['summary',{...params,from:params.to,to:params.from},400],
 ['summary',{...params,to:'2099-01-01T00:00:00Z'},400],
 ['summary',{...params,from:'2020-01-01T00:00:00Z',to:'2021-03-01T00:00:00Z'},400],
 ['compare',{...params,devices:'Pump-01,Pump-01'},400],
 ['latest',{metric:'Temperature'},400],['seed-window',{},404],
 ['devices',{node:'other/gateway'},404],['unknown',{},404]];
 for(const [op,p,code]of cases)assert.equal((await get(op,p)).status,code,op+' '+JSON.stringify(p));
 assert.equal((await fetch(base+'/data/status',{method:'POST'})).status,405);
 const browser=await chromium.launch({channel:'chrome',headless:true});
 try{
  const page=await browser.newPage(),errors=[];page.on('pageerror',e=>errors.push(e.message));
  await page.goto(new URL('#data',assistantUrl).href);
  await page.waitForFunction(()=>document.querySelector('#data-device').options.length===5);
  await page.selectOption('#data-device','Pump-01');
  assert.equal(await page.locator('#data-origin').count(),0);
  assert.doesNotMatch(await page.innerText('body'),/simulat|practice data|fictional|made-up/i);
  await page.fill('#data-from','2026-03-02T00:00');await page.fill('#data-to','2026-03-03T00:00');
  await page.click('[data-query=summary]');
  await page.waitForFunction(()=>document.querySelector('#data-results').innerText.includes('"validSamples"'));
  const shown=JSON.parse(await page.innerText('#data-results'));assert.equal(shown.validSamples,values.length);
  await page.selectOption('#data-peers',['Pump-01','Pump-02']);
  await page.click('[data-query=compare]');
  await page.waitForFunction(()=>document.querySelector('#data-results').innerText.includes('"highestAverageDevices"'));
  assert.equal(JSON.parse(await page.innerText('#data-results')).results.length,2);
  assert.deepEqual(errors,[]);
 }finally{await browser.close()}
 const state=await mkdtemp(path.join(tmpdir(),'m2-unavailable-'));
 const probe=createServer();await new Promise(r=>probe.listen(0,'127.0.0.1',r));
 const url='http://127.0.0.1:'+probe.address().port;await new Promise(r=>probe.close(r));
 const child=spawn('dotnet',[process.env.IOT_ASSISTANT_DLL || path.resolve('src/Diagnostics.Lab/bin/Debug/net8.0/Diagnostics.Lab.dll'),
  '--Lab:State',state,'--Lab:LocalTelemetry','true','--Lab:Url',url,'--Lab:ModelProvider','local','--Lab:PumpMonitor','false',
  '--Lab:Historian','Host=127.0.0.1;Port=1;Database=unavailable;Timeout=1'],{stdio:'ignore'});
 try{
  let ready=false;
  for(let i=0;i<60;i++){
   try{if((await fetch(url+'/api/data/devices')).status===200){ready=true;break}}catch{}
   await new Promise(r=>setTimeout(r,100));
  }
  assert.ok(ready,'Inventory should work with database unavailable');
  const failed=await fetch(url+'/api/data/latest');assert.equal(failed.status,503);
  assert.deepEqual(await failed.json(),{error:'Registry or Historian unavailable. Data availability could not be verified.'});
 }finally{
  if(child.exitCode===null){const exit=once(child,'exit');child.kill();await exit;}
  assert.ok(path.resolve(state).startsWith(path.join(path.resolve(tmpdir()),'m2-unavailable-')));
  await rm(state,{recursive:true,force:true});
 }
 console.log('PASS M2 live APIs, one history without holes, arithmetic, limits/errors, GET-only methods, browser summary/comparison and dependency failure.');
})().catch(e=>{console.error(e);process.exitCode=1});
