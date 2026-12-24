async function startDataExplorer(){
 const field=id=>document.getElementById('data-'+id);
 const output=field('results');
 const get=async url=>{const r=await fetch(url);const data=await r.json();if(!r.ok)throw Error(data.error||'Request failed');return data};
 const localInput=t=>{const d=new Date(t);return new Date(d-d.getTimezoneOffset()*60000).toISOString().slice(0,19)};
 const inventory=(await get('/api/data/devices')).devices;
 for(const d of inventory)field('device').add(new Option(d.id,d.id));
 const selected=()=>inventory.find(d=>d.id===field('device').value);
 function metrics(){
  field('metric').replaceChildren();
  for(const m of selected()?.metrics ?? []) {
   const unit=m.unit||(m.type==='bool'?'boolean':'unitless');
   field('metric').add(new Option(m.name+' ('+unit+')',m.id));
  }
  peers();
 }
 function peers(){
  const m=selected()?.metrics.find(m=>m.id===field('metric').value);
  field('peers').replaceChildren();
  for(const d of inventory.filter(d=>m&&d.metrics.some(x=>x.name===m.name&&x.unit===m.unit))){
   const option=new Option(d.id,d.id);option.selected=true;field('peers').add(option);
  }
 }
 field('metric').onchange=async()=>{peers();if(field('origin').value!=='mqtt')await sourceWindow()};
 function recent(){field('to').value=localInput(Date.now());field('from').value=localInput(Date.now()-600000)}
 let windowRequest=0;
 async function sourceWindow(){
  const request=++windowRequest;
  if(field('origin').value==='mqtt'){recent();return}
  try{
   const {window}=await get('/api/data/seed-window?'+new URLSearchParams({device:field('device').value,metric:field('metric').value,origin:field('origin').value}));
   if(request!==windowRequest)return;
   if(!window){field('from').value='';field('to').value='';output.textContent='No generated history for this metric.';return}
   field('from').value=localInput(window.fromUtc);field('to').value=localInput(window.toUtc);
  }catch(e){if(request===windowRequest)output.textContent=e.message}
 }
 field('device').onchange=async()=>{metrics();await sourceWindow()};
 field('origin').onchange=sourceWindow;
 metrics();recent();
 field('actions').onclick=async e=>{
  const op=e.target.dataset.query;if(!op)return;
  try{
   const params=new URLSearchParams();
   if(op==='latest'||op==='history'||op==='summary') {params.set('device',field('device').value);params.set('metric',field('metric').value)}
   if(['history','summary','compare'].includes(op)){
    if(!field('from').value||!field('to').value)throw Error('Select both dates.');
    params.set('from',new Date(field('from').value).toISOString());params.set('to',new Date(field('to').value).toISOString());params.set('origin',field('origin').value);
   }
   if(op==='compare'){
    const metric=selected()?.metrics.find(m=>m.id===field('metric').value);
    params.set('devices',Array.from(field('peers').selectedOptions).map(o=>o.value).join(','));params.set('metric',metric.name);
   }
   output.textContent='Reading data…';
   output.textContent=JSON.stringify(await get('/api/data/'+op+'?'+params),null,2);
  }catch(e){output.textContent=e.message}
 };
}
