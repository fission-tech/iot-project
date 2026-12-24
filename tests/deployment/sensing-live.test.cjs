// Live triggers, outage and scout against the local lab. Changes simulator settings and restores them.
// Start an assistant with fresh state first, then set IOT_ASSISTANT_URL. Any working model will do.
const assert=require('node:assert/strict');
const {chromium}=require('playwright');
const base=process.env.IOT_ASSISTANT_URL||'http://127.0.0.1:5480', simulator='http://127.0.0.1:15320/api/simulation';
const delay=ms=>new Promise(resolve=>setTimeout(resolve,ms));
const started=Date.now(), log=text=>console.log('['+Math.round((Date.now()-started)/1000)+' s] '+text);

async function request(url,method='GET',body,expected=200,headers={}){
  const response=await fetch(url,{method,headers:{'Content-Type':'application/json',...headers},body:body===undefined?undefined:JSON.stringify(body)});
  assert.equal(response.status,expected,method+' '+url);
  const text=await response.text();
  return text?JSON.parse(text):null;
}
async function until(what,read,seconds=150){
  for(const end=Date.now()+seconds*1000;Date.now()<end;await delay(2000)){const found=await read();if(found)return found}
  throw Error('Timed out waiting for '+what);
}
const incidents=()=>request(base+'/api/incidents');
const find=(device,pattern)=>async()=>(await incidents()).find(i=>i.device===device&&i.pattern===pattern&&i.origin==='live');

(async()=>{
  const initial=Object.fromEntries((await request(simulator)).map(d=>[d.id,d.settings]));
  const set=(id,change)=>request(simulator+'/'+id,'PUT',{...initial[id],...change});
  assert.equal((await request(base+'/api/alerts')).length,0,'Use an assistant with fresh state.');
  const trigger=(await request(base+'/api/monitoring')).triggers[0].trigger;
  for(const [url,method] of [['/api/triggers','POST'],['/api/triggers/'+trigger.id,'PUT'],['/api/scout/review','POST'],['/api/incidents/1/acknowledge','POST'],['/api/incidents/1/review','POST']])
    await request(base+url,method,{},403,{Origin:'http://unrelated.example'});
  const invalid=await request(base+'/api/triggers','POST',{kind:'threshold',name:'Bad',device:'Pump-02',metric:'Flow',settings:{direction:'above',limit:5,clear:6},forSeconds:60,severity:'info'},400);
  assert.match(invalid.error,/recovery level/);
  const foreign=await new Promise((resolve,reject)=>require('node:http').get(base+'/api/alerts',{headers:{Host:'example.test'}},r=>{r.resume();resolve(r.statusCode)}).on('error',reject));
  assert.equal(foreign,400,'Another host name is refused');
  log('PASS cross-site requests, foreign host names and an invalid trigger are refused.');

  const browser=await chromium.launch({channel:'chrome',headless:true});
  try{
    for(const id of ['Pump-01','Pump-02','Motor-01'])await set(id,{running:true,scenario:'normal',load:50});
    const page=await browser.newPage({viewport:{width:1250,height:1000}});
    const errors=[];page.on('pageerror',e=>errors.push(e.message));
    await page.goto(base);
    // Incidents have their own tab, so that they do not cover the conversation.
    await page.locator('#text').waitFor();
    assert.equal(await page.locator('#alerts').isVisible(),false);
    await page.getByRole('link',{name:'Incidents'}).click();
    await page.getByText('Monitoring is working. 5 devices').waitFor();
    await page.getByText(/^Triggers \(/).click();
    // One new threshold trigger, made in the browser.
    await page.getByRole('button',{name:'Add trigger'}).click();
    const form=page.locator('#trigger-form');
    await form.getByLabel('Name').fill('High pump flow');
    await form.getByLabel('Device').selectOption('Pump-02');
    await form.getByLabel('Metric').selectOption('Flow');
    await form.getByLabel('Limit').fill('70');
    await form.getByLabel('Recovers at').fill('80');
    await form.getByLabel('Must last').fill('30');
    await form.getByLabel('Severity').selectOption('info');
    await form.getByRole('button',{name:'Create trigger'}).click();
    await page.getByText('The recovery level must be on the normal side').waitFor();
    await form.getByLabel('Recovers at').fill('67');
    await form.getByRole('button',{name:'Create trigger'}).click();
    await page.getByText('Trigger saved.').waitFor();
    log('PASS a trigger was refused, corrected and saved in the browser.');
    // Two more types, short enough for a live check.
    await request(base+'/api/triggers','POST',{kind:'deviation',name:'Quick temperature deviation',device:'Pump-01',metric:'Temperature',settings:{direction:'either',limit:1},forSeconds:60,severity:'warning'});
    await request(base+'/api/triggers','POST',{kind:'event',name:'Device disconnected',device:'Motor-01',settings:{event:'DDEATH',count:1,windowMinutes:2},severity:'info'});
    await set('Pump-01',{scenario:'frozen-sensor'});
    await delay(25000);
    assert.equal((await request(base+'/api/alerts')).length,0,'Nothing is unusual yet.');

    await set('Pump-01',{scenario:'frozen-sensor',load:72});
    await set('Pump-02',{load:75});
    await set('Motor-01',{scenario:'offline'});
    const outage=await until('the outage',find('Motor-01','Communication outage'));
    log('Outage. '+outage.evidence.finding);
    const flow=await until('the threshold',find('Pump-02','High pump flow'));
    log('Threshold. '+flow.evidence.finding);
    const unusual=await until('the deviation',find('Pump-01','Quick temperature deviation'),240);
    log('Deviation. '+unusual.evidence.finding);
    log('Event. '+(await until('the event',find('Motor-01','Device disconnected'))).evidence.finding);
    const open=await request(base+'/api/alerts');
    assert.ok(!open.some(i=>i.device==='lab-gw'||i.pattern==='Communication outage'&&i.device!=='Motor-01'),'Only Motor-01 is out.');
    assert.equal(open[0].severity,'alarm');
    await page.locator('#alert-counts').getByText('1 alarm').waitFor();
    await page.getByRole('link',{name:'Chat'}).click();
    await page.locator('#alerts').waitFor({state:'hidden'});
    await page.locator('#incident-count').getByText(/^\d+ open$/).waitFor();
    await page.getByRole('link',{name:'Incidents'}).click();
    const drafted=await until('investigations',async()=>{const rows=(await incidents()).filter(i=>i.origin==='live');return rows.every(i=>i.modelDraft)&&rows},240);
    log('PASS '+drafted.length+' incidents were investigated with '+[...new Set(drafted.flatMap(i=>i.evidence.tools.map(t=>t.name+(t.error?' (error)':''))))].join(', ')+'.');
    if(process.env.SCREENSHOTS)await page.screenshot({path:process.env.SCREENSHOTS+'/alerts.png',fullPage:true});
    const row=page.locator('.alert').filter({hasText:'Motor-01 · Communication outage'});
    await row.getByRole('button',{name:'Acknowledge'}).click();
    await row.getByText('Acknowledged').waitFor();
    log('PASS the banner counts by severity and an alert was acknowledged.');

    for(const id of ['Pump-01','Pump-02','Motor-01'])await set(id,{running:true,scenario:'normal',load:50});
    for(const [device,pattern] of [['Motor-01','Communication outage'],['Pump-02','High pump flow'],['Pump-01','Quick temperature deviation'],['Motor-01','Device disconnected']]){
      const closed=await until(pattern+' to recover',async()=>{const i=await find(device,pattern)();return i.recoveredUtc&&i},300);
      log(pattern+' recovered after '+Math.round((new Date(closed.recoveredUtc)-new Date(closed.startedUtc))/1000)+' s.');
      assert.equal(closed.closure,null);
    }
    await page.getByText(/^Scout reviews/).click();
    const before=(await request(base+'/api/scout')).length;
    await page.getByRole('button',{name:'Review now'}).click();
    const run=await until('the scout review',async()=>{const runs=await request(base+'/api/scout');return runs.length>before&&runs[0].finishedUtc&&runs[0]});
    log('Scout. '+run.status+'. '+run.result+(run.askedModel?' About '+run.tokens+' tokens.':'')+' Flags: '+(run.checked.flatMap(d=>Object.entries(d.flags).map(([m,f])=>d.device+' '+m+' '+f)).join('; ')||'none'));
    assert.equal(run.checked.length,5);
    const mine=(await request(base+'/api/monitoring')).triggers.find(t=>t.trigger.name==='High pump flow').trigger;
    await page.getByRole('button',{name:'Disable High pump flow on Pump-02'}).click();
    await page.getByRole('button',{name:'Enable High pump flow on Pump-02'}).waitFor();
    assert.equal((await request(base+'/api/monitoring')).triggers.find(t=>t.trigger.id===mine.id).trigger.enabled,false);
    if(process.env.SCREENSHOTS)await page.screenshot({path:process.env.SCREENSHOTS+'/triggers.png',fullPage:true});
    assert.deepEqual(errors,[]);
    log('PASS recovery, scout review and disabling a trigger.');
  }finally{
    await browser.close();
    for(const [id,settings] of Object.entries(initial))await request(simulator+'/'+id,'PUT',settings);
  }
})().catch(error=>{console.error(error);process.exitCode=1});
