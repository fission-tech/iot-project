// Run after dotnet build IoT.sln. Uses disposable local state and a scripted model response for repeatability.
const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {once} = require('node:events');
const {createServer,get} = require('node:http');
const {mkdtemp,rm} = require('node:fs/promises');
const {tmpdir} = require('node:os');
const path = require('node:path');
const delay = ms=>new Promise(resolve=>setTimeout(resolve,ms));

async function check() {
  const state = await mkdtemp(path.join(tmpdir(),'skid-check-'));
  const project = path.resolve(__dirname,'../../src/Diagnostics.Lab');
  const calls = [];
  const model = createServer(async (req,res)=>{
    let body='';
    for await(const chunk of req) body+=chunk;
    calls.push(JSON.parse(body));
    const content = calls.length===1 ? '{"lookup":"history","run":66,"from":40,"to":44}' : 'Evidence reviewed.';
    res.setHeader('Content-Type','application/json');
    res.end(JSON.stringify({choices:[{message:{content}}]}));
  });
  await new Promise(resolve=>model.listen(0,'127.0.0.1',resolve));
  const probe=createServer();
  await new Promise(resolve=>probe.listen(0,'127.0.0.1',resolve));
  const url='http://127.0.0.1:'+probe.address().port;
  await new Promise(resolve=>probe.close(resolve));
  let child;
  async function start() {
    child=spawn('dotnet',[process.env.IOT_ASSISTANT_DLL || path.join(project,'bin/Debug/net8.0/Diagnostics.Lab.dll'),'--Lab:State',state,
      '--Lab:Url',url,'--Lab:ModelProvider','local','--Lab:ModelUrl','http://127.0.0.1:'+model.address().port],{cwd:project,stdio:'ignore'});
    for(let i=0;i<80;i++) {
      if(child.exitCode!==null) throw Error('Lab exited early');
      try {if((await fetch(url+'/api/runs')).ok) return;} catch {}
      await delay(150);
    }
    throw Error('Lab failed to start');
  }
  async function stop() {
    if(child && child.exitCode===null && !child.signalCode) {
      const ended=once(child,'exit'); child.kill(); await ended;
    }
  }
  async function api(route,body) {
    const res=await fetch(url+'/api/'+route,body===undefined?{}:{method:'POST',
      headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
    assert.ok(res.ok,route+' '+res.status);
    return res.json();
  }
  try {
    await start();
    assert.equal((await api('runs')).length,96);
    const silence=await api('report/66/44'), replay=await api('report/66/79'), gap=await api('report/70/79');
    assert.ok(silence.availableSamples<45 && silence.latest.minute<44 && silence.lateSamples===0);
    assert.equal(silence.forecast.trips,null);
    assert.equal(replay.availableSamples,80);
    assert.ok(replay.lateSamples>0);
    assert.ok(gap.availableSamples<80 && gap.lateSamples===0);
    assert.ok((await api('manuals?q=offset%20transmitter%20drift')).some(p=>p.document==='FT-12'));
    const c=await api('chats',{run:66,minute:44});
    await api('chats/'+c.id+'/messages',{text:'Investigate the missing measurements.'});
    assert.equal(calls.length,2);
    assert.match(calls[1].messages.at(-1).content,/"samples":\[\]/);
    assert.ok(!JSON.stringify(calls).includes('evaluation_truth'));
    assert.equal((await api('chats/'+c.id)).messages.length,2);
    await stop(); await start();
    assert.equal((await api('chats/'+c.id)).messages.length,2);
    const c2=await api('chats',{run:65,minute:44});
    const f=await api('chats/'+c2.id+'/messages',{text:'How likely is a pump stop?'});
    assert.match(f.answer,/2 of 7.*15 minutes/);
    assert.equal((await fetch(url+'/api/report/66/80')).status,400);
    const foreign=await new Promise((resolve,reject)=>get(url+'/api/runs',{headers:{Host:'example.test'}},r=>{r.resume();resolve(r.statusCode)}).on('error',reject));
    assert.equal(foreign,400,'Another host name is refused');
    console.log('PASS: cutoff, replay, acquisition gaps, abstention, manual retrieval, bounded lookup, forecast and saved chat.');
  } finally {
    await stop();
    await new Promise(resolve=>model.close(resolve));
    await rm(state,{recursive:true,force:true});
  }
}
check().catch(e=>{console.error(e);process.exitCode=1;});
