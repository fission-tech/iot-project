function startDeviceIncidents(){
  const panel=el('pump-incidents');
  const status=el('pump-review-status');
  const drafts=new Map();
  let previous='', loading=false, saving=false;

  function card(row){
    const article=element('article','');
    const state=row.recoveredUtc?'Recovered':'Open';
    const title=element('h3',row.device+' · Incident '+row.id+' · '+state);
    article.append(title,element('p','Detected '+new Date(row.startedUtc).toLocaleString()));
    article.append(element('p',row.pattern));
    article.append(element('p',row.modelDraft?'Model draft':'Evidence report'),element('p',row.report,'body'));
    const guide=element('a','Simulated troubleshooting guide');
    guide.href='/guides/'+encodeURIComponent(row.device.toLowerCase());
    guide.target='_blank';
    guide.rel='noopener';
    article.append(guide);
    const facts=element('details','');
    const measurements=row.evidence.samples.map(sample=>{
      const values=Object.entries(sample.values).map(([name,value])=>{
        const unit=row.evidence.signals?.[name]??'';
        return name+' '+(unit==='boolean'?String(value===1):value+' '+unit);
      });
      return new Date(sample.time).toLocaleTimeString()+': '+values.join(' · ');
    });
    facts.append(element('summary','Live measurements'),element('pre',measurements.join('\n')));
    if(row.evidence.previousReviews.length){
      const ids=row.evidence.previousReviews.map(review=>'#'+review.id).join(', ');
      facts.append(element('p','Prior reviews available for this draft: '+ids));
    }
    article.append(facts);
    if(row.evidence.tools?.length){
      const followups=element('details','');
      followups.append(element('summary','Investigation evidence ('+row.evidence.tools.length+')'));
      const names={get_device_history:'Device history',get_device_events:'Device and gateway events',read_device_guide:'Troubleshooting guide'};
      for(const tool of row.evidence.tools){
        const entry=element('details','');
        entry.append(element('summary',(names[tool.name]??tool.name)+(tool.error?' · unavailable':'')+' · '+tool.durationMs+' ms'),
          element('pre',JSON.stringify({arguments:tool.arguments,result:JSON.parse(tool.result)},null,2)));
        followups.append(entry);
      }
      article.append(followups);
    }
    if(row.decision){
      article.append(element('p',(row.decision==='approved'?'Approved':'Corrected')+(row.note?' · '+row.note:'')));
      return article;
    }
    const field=element('textarea','');
    field.id='pump-note-'+row.id;
    field.maxLength=1000;
    field.rows=2;
    field.value=drafts.get(row.id)??'';
    field.oninput=()=>drafts.set(row.id,field.value);
    const label=element('label','Review notes');
    label.htmlFor=field.id;
    const approve=element('button','Approve report');
    const correct=element('button','Save correction');
    const actions=element('div','','actions');
    actions.append(approve,correct);
    article.append(label,field,actions);
    approve.onclick=()=>review(row,'approved',field.value);
    correct.onclick=()=>review(row,'corrected',field.value);
    return article;
  }

  async function refresh(){
    if(loading||saving)return;
    loading=true;
    try{
      const reports=await api('incidents');
      if(saving)return;
      panel.hidden=false;
      const snapshot=JSON.stringify(reports);
      if(snapshot===previous)return;
      previous=snapshot;
      el('pump-reports').replaceChildren(...(reports.length?reports.map(card):[
        element('p','No incidents recorded.')
      ]));
    }catch(error){
      if(!panel.hidden)status.textContent=error.message;
    }finally{loading=false}
  }

  async function review(row,decision,note){
    if(saving)return;
    if(decision==='corrected'&&!note.trim()){
      status.textContent='Enter what the report missed or got wrong.';
      return;
    }
    saving=true;
    try{
      await api('incidents/'+row.id+'/review',{decision,note,expectedModelDraft:row.modelDraft});
      drafts.delete(row.id);
      status.textContent='Review saved.';
    }catch(error){status.textContent=error.message}
    finally{saving=false;await refresh()}
  }

  api('monitoring').then(config=>{
    const details=element('details','');
    details.append(element('summary','Monitoring rules · every '+config.pollSeconds+' seconds'));
    for(const rule of config.devices){
      details.append(element('p',rule.device+' · '+rule.pattern+' · '+rule.samples+' samples'));
    }
    if(!config.devices.length)details.append(element('p','All device rules are disabled.'));
    el('monitor-rules').append(details);
    refresh();
    setInterval(refresh,5000);
  }).catch(()=>{});
}
