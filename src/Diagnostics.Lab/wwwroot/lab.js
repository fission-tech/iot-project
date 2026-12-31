const el = id => document.getElementById(id);
let active, busy = false;
// Incidents and device data are shared by all conversations, so each has its own tab. Replay mode only has the chat.
const views = ['chat','incidents','data'], scrolled = {};
let view = 'chat';
function showView() {
  const asked = location.hash.slice(1);
  const next = !el('tabs').hidden && views.includes(asked) && !el('tab-'+asked).hidden ? asked : 'chat';
  if(next!==view) scrolled[view]=scrollY;
  for(const name of views) {
    el('view-'+name).hidden = name!==next;
    el('tab-'+name).setAttribute('aria-current',name===next?'page':'false');
  }
  if(next!==view) scrollTo(0,scrolled[next]??0);
  view=next;
}
history.scrollRestoration = 'manual';
window.addEventListener('hashchange',showView);
async function api(url, body) {
  const response = await fetch('/api/' + url, body === undefined ? {} : {
    method: 'POST', headers: {'Content-Type':'application/json'}, body: JSON.stringify(body)
  });
  if (!response.ok) throw Error((await response.json().catch(()=>({}))).error || 'Request failed ('+response.status+')');
  return response.json();
}
function element(type, text, cls) {
  const node = document.createElement(type);
  node.textContent = text;
  if (cls) node.className = cls;
  return node;
}
function renderTurn(turn,tools,how,charts=[]) {
  const box = element('article','','assistant'===turn.role?'reply':'question');
  box.append(element('span',turn.role==='user'?'You':'Assistant','role'),element('p',turn.content,'body'));
  for(const chart of charts) box.append(drawChart(chart));
  if(tools?.length) {
    const details=element('details','');
    const technical=element('details','');
    technical.append(element('summary','Technical details'),element('pre',JSON.stringify(tools,null,2)));
    details.append(element('summary','How I worked this out'),element('p',how||'I could not find matching data.','body'),technical);
    box.append(details);
  }
  el('messages').append(box);
}
async function report() {
  if(!el('local').hidden) return;
  const r = await api('report/'+el('run').value+'/'+el('minute').value);
  const content = el('report');
  content.replaceChildren(element('p',r.asset+' · '+r.startUtc+' · '+r.availableSamples+'/'+r.expectedSamples+' samples received'));
  r.findings.forEach(f=>content.append(element('p',f)));
  const forecast = r.forecast;
  content.append(element('p',forecast.status+(forecast.neighbors?' · '+forecast.trips+'/'+forecast.neighbors+' earlier runs.':'')));
  const raw = element('details','');
  raw.append(element('summary','Measurements and reference runs'),element('pre',JSON.stringify(r,null,2)));
  content.append(raw);
}
async function list() {
  el('threads').replaceChildren();
  for (const thread of await api('chats')) {
    const button = element('button',thread.title);
    button.setAttribute('aria-current',String(thread.id===active));
    button.onclick = () => { location.hash='chat'; task(()=>openThread(thread.id)); };
    el('threads').append(button);
  }
}
async function openThread(id) {
  const {chat,messages,evidence=[]} = await api('chats/'+id);
  active=id;
  el('run').value=chat.run;
  el('minute').value=chat.minute;
  el('messages').replaceChildren();
  messages.forEach((turn,i)=>{ const found=evidence.find(e=>e.turnIndex===i); renderTurn(turn,found?.tools,found?.how,found?.charts); });
  el('suggest').hidden=messages.length>0;
  await report();
  await list();
}
async function draft() {
  active=null;
  el('messages').replaceChildren();
  el('suggest').hidden=false;
  await report();
  await list();
}
// Only the conversation waits for an answer. The other tabs stay usable.
const chatControls = () => document.querySelectorAll(':is(aside,#view-chat) :is(button,select,input,textarea)');
async function task(fn) {
  if(busy) return;
  busy=true;
  chatControls().forEach(x=>x.disabled=true);
  el('status').textContent='';
  try { await fn(); } catch(error) { el('status').textContent=error.message; }
  finally {
    busy=false;
    chatControls().forEach(x=>x.disabled=false);
  }
}
el('new').onclick=()=>{location.hash='chat';task(draft);};
el('apply').onclick=()=>task(draft);
el('run').onchange=el('minute').onchange=()=>task(draft);
el('suggest').onclick=e=>{if(e.target.tagName==='BUTTON'){el('text').value=e.target.textContent;el('text').focus();}};
document.querySelector('form').onsubmit=e=>{
  e.preventDefault();
  const text=el('text').value.trim();
  if(!text) return;
  task(async()=>{
    if(!active) active=(await api('chats',{run:Number(el('run').value),minute:Number(el('minute').value)})).id;
    el('status').textContent='Reading the evidence and generating a response…';
    await api('chats/'+active+'/messages',{text,live:el('live').checked});
    el('text').value='';
    el('status').textContent='';
    await openThread(active);
  });
};
async function refreshLocal() {
  const output=el('readings');
  try {
    const {readings:rows}=await api('data/latest');
    output.replaceChildren();
    if(!rows.length) output.textContent='Waiting for local readings…';
    for(const id of new Set(rows.map(r=>r.device))) {
      const samples=rows.filter(r=>r.device===id);
      output.append(element('strong',id),element('pre',samples.map(r=>
        (r.time?r.time.slice(0,19).replace('T',' '):'No observation')+'   '+r.metric+'  '+(r.value ?? '—')+' '+r.unit+'  '+r.quality+(r.stale?' · stale':'')
      ).join('\n')));
    }
  } catch(error) { output.textContent=error.message; }
  setTimeout(refreshLocal,10000);
}
task(async()=>{
  const runs=await api('runs');
  if(!runs.length) {
    document.title=document.querySelector('h1').textContent='Local IoT assistant';
    document.querySelectorAll('.controls,details:not(#local)').forEach(x=>x.style.display='none');
    el('live').parentElement.hidden=true;
    el('text').placeholder='Ask about devices, readings, trends, past incidents or possible causes';
    el('suggest').replaceChildren(...['Which devices are reporting?', 'What is Pump-01’s temperature?', 'How does Motor-01 temperature in January compare with now? Is the weather affecting it?', 'Show me a chart of Pump-01’s average temperature per month in 2026.', 'Has Pump-01 had flow problems before?'].map(q=>element('button',q)));
    el('local').hidden=false;
    el('tabs').hidden=false;
    showView();
    el('simulation-links').hidden=false;
    startDeviceIncidents();
    // The chat does not need the explorer, so its error is shown on its own tab.
    await startDataExplorer().catch(error=>{ el('data-results').textContent='Devices could not be loaded. Refresh to try again. '+error.message; });
    refreshLocal();
  }
  for(const run of runs) el('run').add(new Option('Run '+run.id+' · '+run.asset,run.id));
  el('run').value='65';
  const chats=await api('chats');
  if(chats.length) await openThread(chats[0].id); else await draft();
});
