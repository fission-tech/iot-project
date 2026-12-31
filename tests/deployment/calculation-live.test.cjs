// 30 calculation questions with answers worked out separately from the practice year of scripts/Seed-LabHistory.ps1, in the UTC+5 timezone.
//   node calculation-live.test.cjs queries   runs a correct query for each through the calculate tool, without a model. Needs IOT_DATA_CONNECTION and a built server.
//   node calculation-live.test.cjs           asks the running assistant. IOT_QUESTION_PAUSE_MS=60000 stays within a free cloud quota, IOT_QUESTIONS=1-10 asks some of them.
// The three questions without an answer pass only if the text says that something is missing.
//   IOT_QUESTION_FILE=./period-questions.json   uses the 20 questions about what happened and about two devices instead. "queries" then runs the review behind each.
// The model's text is only searched for the right numbers and names, so read the answers as well.
const {spawn}=require('node:child_process'),path=require('node:path');
const questions=require(process.env.IOT_QUESTION_FILE||'./calculation-questions.json'),zone='+05:00';
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const iso=t=>(t.includes('T')?t:t+'T00:00:00')+zone;
const clean=text=>text.replace(/[\u2010-\u2012\u2212]/g,'-').replace(/[\u00a0\u202f]/g,' ').replace(/(\d)[ ,](?=\d{3}\b)/g,'$1');
const close=(a,b)=>Math.abs(a-b)<=Math.max(0.06,Math.abs(b)*0.006);
async function queries(){
 const child=spawn('dotnet',[path.resolve('logs/m3-checks/IoT.McpServer.dll')],{stdio:['pipe','pipe','ignore']});
 const waiting={};let buffer='',id=0;
 child.stdout.on('data',d=>{buffer+=d;for(let i;(i=buffer.indexOf('\n'))>=0;buffer=buffer.slice(i+1)){const line=buffer.slice(0,i).trim();if(line){const m=JSON.parse(line);waiting[m.id]?.(m)}}});
 const send=m=>child.stdin.write(JSON.stringify({jsonrpc:'2.0',...m})+'\n');
 const call=(method,params)=>new Promise(r=>{waiting[++id]=r;send({id,method,params})});
 try{
  await call('initialize',{protocolVersion:'2025-03-26',capabilities:{},clientInfo:{name:'check',version:'1'}});send({method:'notifications/initialized'});
  let wrong=0,count=0;
  for(const {question,query} of questions.filter(q=>q.query)){
   const reply=await call('tools/call',{name:'calculate',arguments:{sql:query.sql,devices:query.devices,metrics:query.metrics,fromUtc:iso(query.from),toUtc:iso(query.to),origin:query.origin||'history'}});
   const value=JSON.parse(reply.result.content[0].text).rows?.[0]?.[0];count++;
   if(typeof query.result==='number'?!close(value,query.result):value!==query.result){wrong++;console.error('WRONG '+question+'\n  '+reply.result.content[0].text)}
  }
  const reviews=questions.filter(q=>q.review);
  // A review reads the whole year, so four run at the same time.
  await Promise.all([0,1,2,3].map(async n=>{for(const {question,review,finds} of reviews.filter((_,i)=>i%4===n)){
   const reply=await call('tools/call',{name:'review_period',arguments:{fromUtc:iso(review.from),toUtc:iso(review.to),devices:review.devices,origin:'history'}});
   const text=reply.result.content[0].text;count++;
   if(finds.some(f=>!new RegExp(f).test(text))||text.length>4500){wrong++;console.error('WRONG '+question+' ('+text.length+' characters)\n  '+text)}
  }}));
  if(wrong)throw Error(wrong+' of '+count+' queries gave another result');
  console.log('PASS '+count+' reference '+(questions.some(q=>q.review)?'reviews of a period':'queries through the calculate tool'));
 }finally{child.kill()}
}
async function ask(){
 const base=(process.env.IOT_ASSISTANT_URL||'http://127.0.0.1:5400')+'/api';
 const api=async(url,body)=>{const r=await fetch(base+url,body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body),signal:AbortSignal.timeout(130000)}:{});return r.json()};
 const [first,last]=(process.env.IOT_QUESTIONS||'1-'+questions.length).split('-').map(Number);
 let right=0,asked=0;
 for(const [i,{question,numbers=[],words,never,truth}] of [...questions.entries()].slice(first-1,last??first)){
  if(asked++)await delay(Number(process.env.IOT_QUESTION_PAUSE_MS||0));
  const chat=await api('/chats',{run:0,minute:0});
  const answer=(await api('/chats/'+chat.id+'/messages',{text:question})).answer||'';
  const tools=(await api('/chats/'+chat.id)).evidence?.at(-1)?.tools||[];
  const text=clean(answer),found=(text.match(/-?\d+(?:\.\d+)?/g)||[]).map(Number);
  const ok=numbers.every(n=>found.some(f=>close(f,n)))&&[words||[]].flat().every(w=>new RegExp(w,'is').test(text))&&!(never&&new RegExp(never,'is').test(text));
  if(ok)right++;
  console.log(`\n${ok?'RIGHT':'WRONG'} ${i+1}. ${question}\n${truth?'  TRUE: '+truth+'\n':''}${answer}\n  ${tools.map(t=>t.name+(t.error?' (failed)':'')+(t.name==='review_period'||t.name==='correlate_metrics'?': '+JSON.stringify(t.arguments):t.arguments.sql?': '+[t.arguments.devices,t.arguments.metrics,t.arguments.sql].join(' | '):'')).join('\n  ')}`);
 }
 console.log(`\n${right} of ${asked} right`);
}
(process.argv[2]==='queries'?queries():ask()).catch(e=>{console.error(e);process.exitCode=1});
