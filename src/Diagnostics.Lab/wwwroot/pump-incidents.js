function startDeviceIncidents(){
  const panel=el('pump-incidents');
  const status=el('pump-review-status');
  const drafts=new Map();
  let previous='', loading=false, saving=false;

  function card(row){
    const article=element('article','');
    const generated=row.origin==='generated';
    const state=!row.recoveredUtc?'Open':row.closure?'Closed. '+row.closure:'Recovered';
    const title=element('h3',(row.device==='lab-gw'?'Gateway':row.device)+' · Incident '+row.id+' · '+state);
    article.append(title,element('p','Detected '+new Date(row.startedUtc).toLocaleString()+(row.recoveredUtc?' · ended '+new Date(row.recoveredUtc).toLocaleString():'')+
      (row.acknowledgedUtc?' · acknowledged '+new Date(row.acknowledgedUtc).toLocaleString():'')));
    const pattern=element('p','');
    if(!generated)pattern.append(element('span',row.severity,'badge '+row.severity));
    pattern.append(element('span',row.pattern));
    article.append(pattern);
    article.append(element('p',generated?'Fictional past incident':row.modelDraft?'Model draft':'Evidence report'),element('p',row.report,'body'));
    if(row.modelDraft&&row.evidence.finding)article.append(element('p','Trigger. '+row.evidence.finding));
    if(row.related.length)article.append(element('p','Related triggers. '+row.related.map(r=>r.name+' since '+new Date(r.fromUtc).toLocaleString()+(r.toUtc?' until '+new Date(r.toUtc).toLocaleString():'')+' ('+r.finding+')').join(' ')));
    if(row.investigation==='pending')article.append(element('p',row.attempts?'Investigation failed '+row.attempts+
      (row.attempts===1?' time':' times')+'. Next try '+new Date(row.nextAttemptUtc).toLocaleString()+'.':'Investigation in progress.'));
    if(row.investigation==='failed')article.append(element('p','Investigation failed after '+row.attempts+' tries. Review the measurements directly.'));
    const guide=element('a','Simulated troubleshooting guide');
    guide.href='/guides/'+encodeURIComponent(row.device.toLowerCase());
    guide.target='_blank';
    guide.rel='noopener';
    if(/^(Pump-0[12]|Motor-01|Tank-01)$/.test(row.device))article.append(guide);
    const facts=element('details','');
    const measurements=row.evidence.samples.map(sample=>{
      const values=Object.entries(sample.values).map(([name,value])=>{
        const unit=row.evidence.signals?.[name]??'';
        return name+' '+(value===null?'missing':unit==='boolean'?value===1?'true':value===0?'false':'true '+Math.round(value*100)+'% of the time':value+' '+unit);
      });
      return new Date(sample.time).toLocaleString()+': '+values.join(' · ');
    });
    facts.append(element('summary',generated?'Generated measurements':'Live measurements'),element('pre',measurements.join('\n')||'No readings.'));
    if(row.evidence.previousReviews.length){
      const ids=row.evidence.previousReviews.map(review=>'#'+review.id).join(', ');
      facts.append(element('p','Prior reviews available for this draft: '+ids));
    }
    article.append(facts);
    if(row.evidence.tools?.length){
      const followups=element('details','');
      followups.append(element('summary','Investigation evidence ('+row.evidence.tools.length+')'));
      const names={get_device_history:'Device history',get_device_events:'Device and gateway events',read_device_guide:'Troubleshooting guide',get_usual_range:'Usual range'};
      for(const tool of row.evidence.tools){
        const entry=element('details','');
        entry.append(element('summary',(names[tool.name]??tool.name)+(tool.error?' · unavailable':'')+' · '+tool.durationMs+' ms'),
          element('pre',JSON.stringify({arguments:tool.arguments,result:JSON.parse(tool.result)},null,2)));
        followups.append(entry);
      }
      article.append(followups);
    }
    if(row.decision){
      article.append(element('p',({approved:'Approved',corrected:'Corrected',rejected:'Rejected'}[row.decision])+(row.note?' · '+row.note:'')));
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
    const reject=element('button','Reject report');
    actions.append(approve,correct,reject);
    article.append(label,field,actions);
    approve.onclick=()=>review(row,'approved',field.value);
    correct.onclick=()=>review(row,'corrected',field.value);
    reject.onclick=()=>review(row,'rejected',field.value);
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
    if(decision!=='approved'&&!note.trim()){
      status.textContent=decision==='rejected'?'Enter why the report is wrong or a false alarm.':'Enter what the report missed or got wrong.';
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

  api('monitoring').then(()=>{
    startSensing();
    refresh();
    setInterval(refresh,5000);
  }).catch(()=>{});
}
