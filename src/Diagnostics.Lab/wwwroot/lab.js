const el = id => document.getElementById(id);
let active, busy = false;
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
function renderTurn(turn) {
  const box = element('article','','assistant'===turn.role?'reply':'question');
  box.append(element('span',turn.role==='user'?'You':'Assistant','role'),element('p',turn.content,'body'));
  el('messages').append(box);
}
async function report() {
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
    button.onclick = () => task(()=>openThread(thread.id));
    el('threads').append(button);
  }
}
async function openThread(id) {
  const {chat,messages} = await api('chats/'+id);
  active=id;
  el('run').value=chat.run;
  el('minute').value=chat.minute;
  el('messages').replaceChildren();
  messages.forEach(renderTurn);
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
async function task(fn) {
  if(busy) return;
  busy=true;
  document.querySelectorAll('button,select,input,textarea').forEach(x=>x.disabled=true);
  el('status').textContent='';
  try { await fn(); } catch(error) { el('status').textContent=error.message; }
  finally {
    busy=false;
    document.querySelectorAll('button,select,input,textarea').forEach(x=>x.disabled=false);
  }
}
el('new').onclick=()=>task(draft);
el('apply').onclick=()=>task(draft);
el('run').onchange=el('minute').onchange=()=>task(draft);
el('suggest').onclick=e=>{if(e.target.tagName==='BUTTON'){el('text').value=e.target.textContent;el('text').focus();}};
document.querySelector('form').onsubmit=e=>{
  e.preventDefault();
  const text=el('text').value.trim();
  if(!text) return;
  task(async()=>{
    if(!active) active=(await api('chats',{run:Number(el('run').value),minute:Number(el('minute').value)})).id;
    el('status').textContent='Reading the evidence and generating a local response…';
    await api('chats/'+active+'/messages',{text,live:el('live').checked});
    el('text').value='';
    el('status').textContent='';
    await openThread(active);
  });
};
task(async()=>{
  for(const run of await api('runs')) el('run').add(new Option('Run '+run.id+' · '+run.asset,run.id));
  el('run').value='65';
  const chats=await api('chats');
  if(chats.length) await openThread(chats[0].id); else await draft();
});
