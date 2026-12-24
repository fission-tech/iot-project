const root=document.querySelector('#devices'),status=document.querySelector('#status');
const labels={'normal':'Normal','restriction':'Outlet restriction','frozen-sensor':'Frozen primary sensor','heatwave':'Heatwave','offline':'Modbus unit unavailable'};
async function request(url,method='GET',data){
 const r=await fetch(url,{method,headers:{'Content-Type':'application/json'},body:data?JSON.stringify(data):undefined});
 if(!r.ok) throw Error((await r.json().catch(()=>({}))).error || 'Request failed '+r.status);
 return r.status===200 && method==='GET'?r.json():null;
}
function node(tag,text){const n=document.createElement(tag);n.textContent=text;return n;}
async function refresh(){
 try{
 const devices=await request('/api/simulation');
 for(const d of devices){
 let card=document.getElementById(d.id);
 if(!card){
  card=node('article','');card.id=d.id;card.append(node('h2',d.id));
  const form=document.createElement('form');
  form.innerHTML='<label>Load (%)<input name="load" type="number" min="0" max="100" step="1"></label><label>Running<select name="running"><option value="true">Running</option><option value="false">Stopped</option></select></label><label>Scenario<select name="scenario"></select></label><label>Severity (%)<input name="severity" type="number" min="0" max="100"></label><label>Repeat seed<input name="seed" type="number" min="1" max="10000"></label><button>Apply</button><button type="button" class="reset">Reset</button>';
  for(const s of d.scenarios)form.elements.scenario.add(new Option(labels[s],s));
  for(const [k,v]of Object.entries(d.settings))form.elements[k].value=String(v);
  if(d.id==='Weather-01')for(const name of ['load','running','seed'])form.elements[name].closest('label').style.display='none';
  form.onsubmit=async e=>{e.preventDefault();try{
    await request('/api/simulation/'+d.id,'PUT',{load:+form.elements.load.value,running:form.elements.running.value==='true',scenario:form.elements.scenario.value,severity:+form.elements.severity.value,seed:+form.elements.seed.value});
    status.textContent=d.id+' settings saved. Waiting for the next update.';
   }catch(e){status.textContent=e.message}};
  form.querySelector('.reset').onclick=async()=>{try{await request('/api/simulation/'+d.id+'/reset','POST');status.textContent=d.id+' reset. Waiting for the next update.'}catch(e){status.textContent=e.message}};
  card.append(form,node('p',''),document.createElement('table'));root.append(card);
 }
 card.querySelector('p').textContent='Applied: '+labels[d.settings.scenario]+' · step '+d.step+' · '+d.observedUtc;
 const table=card.querySelector('table');table.replaceChildren();
 for(const m of d.metrics){const row=document.createElement('tr');row.append(node('td',m.name),node('td',m.value+' '+m.unit));table.append(row)}
 }
 }catch(e){status.textContent=e.message}
 setTimeout(refresh,2000);
}
refresh();
