// Local lab integration. Run after starting compose.lab.yaml. Restores saved controls.
const assert=require('node:assert/strict');
const {execFileSync}=require('node:child_process');
const {chromium}=require('playwright');
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const base='http://127.0.0.1:15320',registry='http://127.0.0.1:15300';
async function api(url,method='GET',body){
 const r=await fetch(url,{method,headers:{'Content-Type':'application/json'},body:body?JSON.stringify(body):undefined});
 assert.ok(r.ok,method+' '+url+' '+r.status);
 return method==='GET'?r.json():null;
}
async function until(fn,timeout=75000){
 const end=Date.now()+timeout;
 do {if(await fn())return;await delay(1000)}while(Date.now()<end);
 throw Error('Timed out waiting for lab state');
}
async function run(){
 const initial=await api(base+'/api/simulation');
 const pump=()=>api(base+'/api/simulation').then(rows=>rows.find(x=>x.id==='Pump-01'));
 const set=body=>api(base+'/api/simulation/Pump-01','PUT',body);
 const normal={load:50,running:true,scenario:'normal',severity:70,seed:42};
 let browser;
 try{
  assert.equal(initial.length,4);
  assert.equal(initial.flatMap(x=>x.metrics).length,25);
  const invalid=await fetch(base+'/api/simulation/Pump-01',{method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify({...normal,load:101})});
  assert.equal(invalid.status,400);
  assert.deepEqual((await pump()).settings,initial[0].settings);
  const cross=await fetch(base+'/api/simulation/Pump-01/reset',{method:'POST',headers:{Origin:'http://unrelated.example'}});
  assert.equal(cross.status,403);
  browser=await chromium.launch({channel:'chrome',headless:true});
  const page=await browser.newPage();
  const errors=[];page.on('pageerror',e=>errors.push(e.message));
  await page.goto(base);await page.waitForSelector('article');
  assert.equal(await page.locator('article').count(),4);
  await page.locator('#Pump-01 select[name=scenario]').selectOption('frozen-sensor');
  await page.locator('#Pump-01 input[name=load]').fill('85');
  await page.locator('#Pump-01 button').first().click();
  await until(async()=> (await pump()).settings.scenario==='frozen-sensor');
  let p=await pump();
  await until(async()=> (await pump()).step>p.step);
  p=await pump();const frozen=p.metrics[0].value;
  await until(async()=> (await pump()).step>p.step);
  assert.equal((await pump()).metrics[0].value,frozen);
  assert.deepEqual((await api(base+'/api/simulation'))[1].settings,initial[1].settings);
  assert.deepEqual(errors,[]);
  console.log('PASS controls UI, invalid input, origin checks, frozen sensor and device independence');
  await set({...normal,scenario:'offline'});
  await until(async()=>{
   const status=await api(registry+'/device-status');
   return status.devices.find(d=>d.deviceId==='Pump-01')?.state==='offline';
  });
  const status=await api(registry+'/device-status');
  assert.equal(status.devices.find(d=>d.deviceId==='Pump-02').state,'polling');
  console.log('PASS real Modbus failure, while Pump-02 keeps polling');
  await set({...normal,running:false});
  await until(async()=> (await pump()).metrics.find(m=>m.name==='Running').value===0);
  await until(async()=> (await api(registry+'/device-status')).devices.find(d=>d.deviceId==='Pump-01')?.state==='polling');
  assert.equal((await pump()).metrics.find(m=>m.name==='Flow').value,0);
  console.log('PASS equipment stop differs from device offline; gateway recovers');
  await set({...normal,load:65});
  execFileSync('docker',['compose','-f','compose.yaml','-f','compose.lab.yaml','restart','lab-simulator'],{stdio:'pipe'});
  await until(async()=>{try{return (await pump()).settings.load===65}catch{return false}});
  console.log('PASS settings survive simulator restart');
 }finally{
  if(browser)await browser.close();
  for(const d of initial)await api(base+'/api/simulation/'+d.id,'PUT',d.settings);
  await api(base+'/api/simulation/Pump-01/reset','POST');
 }
}
run().catch(e=>{console.error(e);process.exitCode=1});
