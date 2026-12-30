// Alerts, monitoring health, triggers and scout reviews.
function startSensing(){
  const kinds={signature:'Built-in signature',threshold:'Threshold',rate:'Rate of change',stuck:'Stuck reading',deviation:'Deviation from usual',
    outage:'No data',event:'Connection event',schedule:'Scheduled scout review'};
  const events={DDEATH:'Device disconnected',DBIRTH:'Device connected',NDEATH:'Gateway disconnected',NBIRTH:'Gateway connected'};
  const gateway='lab-gw', netVolume='NetVolume';
  const alerts=el('alerts'), root=el('sensing');
  const place=device=>device==='*'?'All devices':device===gateway?'Gateway':device;
  const when=text=>new Date(text).toLocaleString();
  let inventory=[], triggers=[], editing=null, alertsFailed=false;

  const banner=element('div',''), health=element('p',''), note=element('p','');
  note.setAttribute('role','status');
  alerts.append(element('h2','Alerts'),banner,health,note);
  const triggerBox=element('details',''), triggerTitle=element('summary','Triggers'), table=element('table',''), scroll=element('div','','scroll');
  const form=element('form',''), message=element('p','');
  form.id='trigger-form';form.hidden=true;message.setAttribute('role','status');
  const add=element('button','Add trigger');add.id='add-trigger';
  scroll.append(table);triggerBox.append(triggerTitle,add,form,message,scroll);
  const scoutBox=element('details',''), review=element('button','Review now'), scoutNote=element('p',''), runs=element('div','');
  review.id='review-now';scoutNote.setAttribute('role','status');
  scoutBox.append(element('summary','Scout reviews'),element('p','The scout compares every device with its usual behaviour. It asks the model only when something new stands out.'),review,scoutNote,runs);
  root.append(triggerBox,scoutBox);

  async function send(url,method,body){
    const response=await fetch('/api/'+url,{method,headers:{'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});
    const result=await response.json().catch(()=>({}));
    if(!response.ok)throw Error(result.error||'Request failed ('+response.status+')');
    return result;
  }
  // Redraw only what changed, so that focus and open details survive the refresh.
  const drawn=new Map();
  function changed(name,value){const text=JSON.stringify(value);if(drawn.get(name)===text)return false;drawn.set(name,text);return true}

  async function refreshAlerts(){
    try{
      const open=await api('alerts');
      if(alertsFailed){alertsFailed=false;note.textContent=''}
      if(!changed('alerts',open))return;
      const levels=['alarm','warning','info'];
      const waiting=open.filter(i=>!i.acknowledgedUtc);
      alerts.className=levels.find(level=>waiting.some(i=>i.severity===level))??'';
      const tab=el('incident-count');
      tab.hidden=!open.length;tab.textContent=open.length+' open';tab.className='badge '+alerts.className;
      const counts=element('p','');
      counts.id='alert-counts';
      for(const level of levels){
        const count=open.filter(i=>i.severity===level).length;
        if(count)counts.append(element('span',count+' '+level,'badge '+level));
      }
      counts.append(element('span',open.length?waiting.length+' of '+open.length+' open incidents not acknowledged.':'No open incidents.'));
      banner.replaceChildren(counts,...open.map(i=>{
        const row=element('div','','alert'), text=element('p','');
        text.append(element('span',i.severity,'badge '+i.severity),element('span',place(i.device)+' · '+i.pattern+' · since '+when(i.startedUtc)));
        row.append(text);
        if(i.acknowledgedUtc)row.append(element('span','Acknowledged'));
        else{
          const button=element('button','Acknowledge');
          button.onclick=async()=>{try{await send('incidents/'+i.id+'/acknowledge','POST');note.textContent=''}catch(e){note.textContent=e.message}await refreshAlerts()};
          row.append(button);
        }
        return row;
      }));
    }catch(e){alertsFailed=true;note.textContent='Alerts could not be loaded. '+e.message;drawn.delete('alerts')}
  }

  async function refreshMonitoring(){
    let config;
    try{config=await api('monitoring')}
    catch{health.className='problem';health.textContent='The monitoring service does not answer. Nothing is being checked as far as this page can tell.';drawn.delete('health');return}
    const h=config.health, late=h.lastCheckUtc&&Date.now()-new Date(h.lastCheckUtc)>Math.max(60000,config.pollSeconds*4000);
    const silent=h.devices.filter(d=>!d.lastReadingUtc||Date.now()-new Date(d.lastReadingUtc)>60000).map(d=>d.device);
    health.className=h.state==='ok'&&!late?'':'problem';
    health.textContent=late?'Monitoring stopped checking at '+when(h.lastCheckUtc)+'.':h.state==='starting'?'Monitoring is starting.':
      h.problem?h.problem+' Since '+when(h.sinceUtc)+'.':'Monitoring is working. '+h.devices.length+' devices checked every '+config.pollSeconds+' seconds'+(silent.length?'. No recent readings from '+silent.join(', ')+'.':', all reporting.');
    triggers=config.triggers;
    triggerTitle.textContent='Triggers ('+triggers.filter(x=>x.trigger.enabled).length+' on, '+triggers.filter(x=>!x.trigger.enabled).length+' off)';
    if(changed('triggers',triggers.map(x=>[x.trigger,x.status?.state,x.status?.status])))drawTriggers();
  }

  function describe(t){
    const s=t.settings, unit=inventory.find(d=>d.id===t.device)?.metrics.find(m=>m.name===t.metric)?.unit??'';
    const lasting=' for '+t.forSeconds+' s';
    switch(t.kind){
      case 'signature':return Object.entries(s.signature).map(([k,v])=>k+' '+v).join(', ');
      case 'threshold':return t.metric+' '+s.direction+' '+s.limit+' '+unit+lasting+'. Recovers at '+s.clear+' '+unit;
      case 'rate':return t.metric+' '+(s.direction==='either'?'changes':'is '+s.direction)+' by '+s.limit+' '+unit+' in '+s.windowMinutes+' min'+lasting+'. Recovers at '+s.clear;
      case 'stuck':return t.metric+' moves at most '+s.limit+' '+unit+' while '+(s.compareMetric===netVolume?'net flow adds up to':s.compareMetric+' changes by')+' '+s.compareChange+' in '+s.windowMinutes+' min';
      case 'deviation':return t.metric+' '+(s.direction==='either'?'outside':s.direction)+' its usual range by '+s.limit+' '+unit+lasting;
      case 'outage':return 'No good '+(t.metric??'')+' reading'+lasting;
      case 'event':return events[s.event]+' '+s.count+' times in '+s.windowMinutes+' min';
      default:return 'Every '+s.everyHours+' hours';
    }
  }

  function drawTriggers(){
    const head=element('tr','');
    for(const title of ['Trigger','Condition','Now',''])head.append(element('th',title));
    table.replaceChildren(head,...triggers.map(({trigger:t,status})=>{
      const row=element('tr',''), name=element('td',''), state=element('td',''), actions=element('td','');
      name.append(element('span',t.severity,'badge '+t.severity),element('strong',t.name),element('small',place(t.device)+' · '+kinds[t.kind]+(t.builtIn?' · default':'')));
      state.append(element('span',!t.enabled?'Off':t.kind==='schedule'?'On':({Normal:'Normal',Anomalous:'Firing',Unknown:'Not judged'}[status?.state]??'Starting')));
      if(t.enabled&&status)state.append(element('small',status.status));
      const edit=element('button','Edit'), toggle=element('button',t.enabled?'Disable':'Enable');
      edit.setAttribute('aria-label','Edit '+t.name+' on '+place(t.device));toggle.setAttribute('aria-label',(t.enabled?'Disable ':'Enable ')+t.name+' on '+place(t.device));
      edit.onclick=()=>{editing=t;openForm()};
      toggle.onclick=async()=>{try{await send('triggers/'+t.id,'PUT',{enabled:!t.enabled});message.textContent=t.name+(t.enabled?(t.kind==='schedule'?' is off. Incidents it raised still close when their readings are normal again.':' is off. Its open incidents were closed.'):' is on.')}catch(e){message.textContent=e.message}await refresh()};
      actions.append(edit,toggle);
      row.append(name,element('td',describe(t)),state,actions);
      return row;
    }));
  }

  function field(label,control,name){
    const box=element('label',label);control.name=name;box.append(control);form.append(box);return control;
  }
  function choice(label,name,options,value){
    const select=element('select','');
    for(const [id,text] of options)select.add(new Option(text,id));
    if(value!=null&&options.some(([id])=>id===value))select.value=value;
    return field(label,select,name);
  }
  function number(label,name,value,step='any'){
    const input=element('input','');input.type='number';input.step=step;input.required=true;if(value!=null)input.value=value;return field(label,input,name);
  }

  // Built from the type, device and metric. Changing one of these redraws the rest.
  function openForm(keep={}){
    const t=editing, kind=t?.kind??keep.kind??'threshold';
    form.hidden=false;form.replaceChildren();
    if(t)form.append(Object.assign(element('p','Editing '+t.name+' on '+place(t.device)+'. Its name, type and measurement are fixed because saved incidents refer to them.'),{className:'wide'}));
    else{
      choice('Type','kind',Object.entries(kinds).filter(([id])=>id!=='signature'),kind).onchange=e=>openForm({...values(),kind:e.target.value});
      const name=element('input','');name.required=true;name.maxLength=60;name.value=keep.name??'';field('Name',name,'name');
      const devices=[...(['outage','event','schedule'].includes(kind)?[['*','All devices']]:[]),...(['outage','event'].includes(kind)?[[gateway,'Gateway']]:[]),...inventory.map(d=>[d.id,d.id])];
      choice('Device','device',devices,keep.device).onchange=()=>openForm(values());
    }
    const device=t?.device??form.elements.device.value, metrics=inventory.find(d=>d.id===device)?.metrics??[];
    const numeric=metrics.filter(m=>m.type!=='bool');
    if(!t&&['threshold','rate','stuck','deviation'].includes(kind))
      choice('Metric','metric',(kind==='threshold'?metrics:numeric).filter(m=>kind!=='deviation'||m.name!=='Load').map(m=>[m.name,m.name]),keep.metric).onchange=()=>openForm(values());
    if(!t&&kind==='outage'&&metrics.length)choice('Metric','metric',[['','Any'],...metrics.map(m=>[m.name,m.name])],keep.metric);
    const metric=metrics.find(m=>m.name===(t?.metric??form.elements.metric?.value)), unit=metric?.unit?' ('+metric.unit+')':'';
    const s=t?.settings??{};
    const direction=(...options)=>choice('Direction','direction',options.map(o=>[o,o[0].toUpperCase()+o.slice(1)]),s.direction);
    if(kind==='signature')for(const [name,value] of Object.entries(s.signature))number(name,'signature.'+name,value);
    if(kind==='threshold'){direction('above','below');number('Limit'+unit,'limit',s.limit);number('Recovers at'+unit,'clear',s.clear)}
    if(kind==='rate'){direction('rising','falling','either');number('Change'+unit,'limit',s.limit);number('Within minutes','windowMinutes',s.windowMinutes??10,1);number('Recovers at change'+unit,'clear',s.clear)}
    if(kind==='stuck'){
      number('Largest change'+unit,'limit',s.limit);
      const others=numeric.filter(m=>m.name!==metric?.name).map(m=>[m.name,m.name]);
      if(metrics.some(m=>m.name==='InletFlow')&&metrics.some(m=>m.name==='OutletFlow'))others.push([netVolume,'Net flow (L)']);
      choice('While this changes','compareMetric',others,s.compareMetric);number('By at least','compareChange',s.compareChange);number('Within minutes','windowMinutes',s.windowMinutes??120,1);
    }
    if(kind==='deviation'){direction('either','above','below');number('Distance outside usual'+unit,'limit',s.limit)}
    if(kind==='event'){choice('Event','event',Object.entries(events).filter(([id])=>(device===gateway)===(id[0]==='N')),s.event);number('Times','count',s.count??3,1);number('Within minutes','windowMinutes',s.windowMinutes??30,1)}
    if(kind==='schedule'){
      number('Every hours','everyHours',s.everyHours??8,1);
    }
    if(!['signature','stuck','event','schedule'].includes(kind))number('Must last (seconds)','forSeconds',t?.forSeconds??(kind==='deviation'?1800:60),1);
    if(kind!=='schedule')choice('Severity','severity',['info','warning','alarm'].map(x=>[x,x]),t?.severity??keep.severity??'warning');
    const save=element('button',t?'Save changes':'Create trigger'), cancel=element('button','Cancel');
    cancel.type='button';cancel.onclick=()=>{form.hidden=true;editing=null;message.textContent=''};
    form.append(save,cancel);
  }
  const values=()=>Object.fromEntries([...form.elements].filter(x=>x.name).map(x=>[x.name,x.type==='checkbox'?x.checked:x.type==='number'?(x.value===''?null:Number(x.value)):x.value]));

  add.onclick=()=>{editing=null;message.textContent='';openForm()};
  form.onsubmit=async event=>{
    event.preventDefault();
    const {kind,name,device,metric,forSeconds,severity,...rest}=values();
    const signature=Object.fromEntries(Object.entries(rest).filter(([k])=>k.startsWith('signature.')).map(([k,v])=>[k.slice(10),v]));
    const settings=Object.keys(signature).length?{signature}:rest;
    try{
      if(editing)await send('triggers/'+editing.id,'PUT',{settings,forSeconds,severity});
      else await send('triggers','POST',{kind,name,device,metric:metric||null,settings,forSeconds,severity:severity??'warning'});
      message.textContent='Trigger saved.';form.hidden=true;editing=null;
    }catch(e){message.textContent=e.message}
    await refresh();
  };

  async function refreshScout(){
    const list=await api('scout').catch(()=>null);
    if(!list||!changed('scout',list))return;
    runs.replaceChildren(...(list.length?list.map(run=>{
      const box=element('details',''), waiting=run.status==='queued'||run.status==='running';
      box.append(element('summary',when(run.requestedUtc)+' · '+run.reason+' · '+(waiting?'In progress':(run.status==='failed'?'Failed. ':'')+run.result)));
      if(run.askedModel)box.append(element('p','Model asked, about '+run.tokens+' tokens.'));
      if(run.reasoning)box.append(element('p','Scout’s reasoning. '+run.reasoning,'body'));
      for(const f of run.findings)box.append(element('p',f.device+' '+f.metric+' ('+f.severity+'). '+f.status+(f.incident?' Incident '+f.incident+'.':'')+' '+f.why));
      const show=v=>v??'–';
      if(run.checked.length)box.append(element('pre',run.checked.map(d=>d.device+' · readings '+d.coveragePercent+'% complete · '+d.disconnects+' disconnects'+(d.conditions?' · '+d.conditions:'')+(d.flags.connection?'\n  ! '+d.flags.connection:'')+
        d.metrics.map(m=>'\n  '+(d.flags[m.metric]?'! ':'  ')+m.metric+' '+show(m.now)+' '+m.unit+' · usual '+(m.low==null?'unknown, too little comparable history':m.low+' to '+m.high)+' · outside '+m.outsidePercent+'% of the day · daily difference '+m.dailyDifference.map(show).join(' ')+
          (d.flags[m.metric]?'\n      '+d.flags[m.metric]:'')).join('')).join('\n')));
      return box;
    }):[element('p','No reviews yet.')]));
  }
  review.onclick=async()=>{try{await send('scout/review','POST');scoutNote.textContent='The review starts after any running investigation.'}catch(e){scoutNote.textContent=e.message}await refreshScout()};

  async function refresh(){
    await Promise.all([refreshAlerts(),refreshMonitoring(),refreshScout()]);
    // Seen from every tab.
    el('incident-problem').hidden=!alertsFailed&&(health.className!=='problem'||health.textContent==='Monitoring is starting.');
  }
  api('data/devices').then(d=>{inventory=d.devices;drawn.delete('triggers')}).catch(()=>{}).then(refresh);
  alerts.hidden=root.hidden=el('tab-incidents').hidden=false;
  showView();
  setInterval(async()=>{
    if(!inventory.length)await api('data/devices').then(d=>{inventory=d.devices;drawn.delete('triggers')}).catch(()=>{});
    await refresh();
  },5000);
}
