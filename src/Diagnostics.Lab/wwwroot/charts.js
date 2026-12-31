// Draws the charts of an answer as SVG. The server sends every value, name and note, so nothing is calculated here except positions.
const chartColors = ['#257de0','#f47230','#00b894','#f2a600','#ee7fac','#008a17'];
const chartNumber = (value,digits=Math.abs(value)>=10000?0:Math.abs(value)>=10?1:2) => value.toLocaleString('en-US',{maximumFractionDigits:digits});
const chartUnit = unit => !unit ? '' : unit==='%' ? '%' : ' '+unit;
// "Litres" already says its unit.
const chartTitle = (name,unit) => !unit||name.toLowerCase().includes(unit.toLowerCase()) ? name : name+' ('+unit+')';
function chartNode(type,attributes={},text) {
  const node=document.createElementNS('http://www.w3.org/2000/svg',type);
  for(const [name,value] of Object.entries(attributes)) node.setAttribute(name,value);
  if(text!==undefined) node.textContent=text;
  return node;
}
// Round steps such as 0, 20, 40. Bars always start at zero, because their length is the value.
function chartTicks(values,zero,count=5) {
  let low=Math.min(...values), high=Math.max(...values);
  if(zero) { low=Math.min(0,low); high=Math.max(0,high); }
  if(low===high) { low-=Math.abs(low)*0.1||1; high+=Math.abs(high)*0.1||1; if(zero) low=Math.min(0,low+1); }
  const rough=(high-low)/count, power=10**Math.floor(Math.log10(rough));
  const step=[1,2,2.5,5,10].map(x=>x*power).find(x=>x>=rough);
  const first=Math.floor(low/step+1e-9), last=Math.ceil(high/step-1e-9);
  return Array.from({length:last-first+1},(_,i)=>+((first+i)*step).toPrecision(12));
}
const chartRuler=document.createElement('canvas').getContext('2d');
function chartWidth(text) { chartRuler.font='13px system-ui, sans-serif'; return chartRuler.measureText(text).width; }

function drawChart(chart) {
  const figure=element('figure','','chart');
  const caption=element('figcaption','');
  caption.append(element('strong',chart.title),element('span',chart.about));
  figure.append(caption);
  const scatter=chart.type==='scatter';
  if(chart.series.length>1) {
    const legend=element('div','','chart-legend');
    chart.series.forEach((series,i)=>{
      const item=element('span','');
      const key=element('i','',chart.type==='line'?'key line':scatter?'key dot':'key');
      key.style.background=chartColors[i];
      item.append(key,series.name);
      legend.append(item);
    });
    figure.append(legend);
  }
  const plot=element('div','','chart-plot'), tip=element('div','','chart-tip');
  tip.hidden=true;
  figure.append(plot);
  for(const note of chart.notes) figure.append(element('p',note,'chart-note'));
  figure.append(chartTable(chart));
  let drawn=0;
  const draw=()=>{
    const width=Math.floor(plot.clientWidth);
    if(!width||width===drawn) return;
    drawn=width;
    tip.hidden=true;
    plot.replaceChildren(scatter?chartScatter(chart,width,plot,tip):chartPlaces(chart,width,plot,tip),tip);
  };
  new ResizeObserver(draw).observe(plot);
  return figure;
}

// Every value can also be read as text, without a mouse and without colours.
function chartTable(chart) {
  const details=element('details','','chart-table'), table=element('table','');
  details.append(element('summary','Show the numbers'),table);
  const row=(cells,type)=>{ const line=element('tr',''); cells.forEach(c=>line.append(element(type,c))); return line; };
  if(chart.type==='scatter') {
    const grouped=chart.series.length>1, named=chart.series.some(s=>s.points.some(p=>p.label));
    table.append(row([...grouped?['']:[],...named?['']:[],chartTitle(chart.xName,chart.xUnit),chartTitle(chart.yName,chart.yUnit)],'th'));
    for(const s of chart.series) for(const p of s.points) table.append(row([...grouped?[s.name]:[],...named?[p.label||'']:[],chartNumber(p.x),chartNumber(p.y)],'td'));
  } else {
    table.append(row(['',...chart.series.map(s=>chartTitle(s.name||chart.yName,chart.yUnit))],'th'));
    chart.labels.forEach((label,i)=>table.append(row([label,...chart.series.map(s=>s.values[i]==null?chart.empty:chartNumber(s.values[i]))],'td')));
  }
  return details;
}

// The box beside the pointer: the value first, then whose it is.
function showTip(tip,plot,x,y,heading,rows) {
  tip.replaceChildren(element('div',heading));
  for(const {value,name,color} of rows) {
    const line=element('div','','row'), key=element('i','','key line');
    key.style.background=color;
    line.append(key,element('strong',value),element('span',name||''));
    tip.append(line);
  }
  tip.hidden=false;
  tip.style.left=Math.max(0,Math.min(x+14,plot.clientWidth-tip.offsetWidth))+'px';
  if(x+14+tip.offsetWidth>plot.clientWidth) tip.style.left=Math.max(0,x-14-tip.offsetWidth)+'px';
  tip.style.top=Math.max(0,y-tip.offsetHeight-10)+'px';
}
function chartFrame(chart,width,height) {
  const svg=chartNode('svg',{width,height,viewBox:`0 0 ${width} ${height}`,role:'img',tabindex:0});
  svg.setAttribute('aria-label',chart.title+'. '+chart.about+' The numbers are in the table below. Use the arrow keys to read single values.');
  return svg;
}

// Lines and bars: one position per label.
function chartPlaces(chart,width,plot,tip) {
  const bars=chart.type==='bar', values=chart.series.flatMap(s=>s.values).filter(v=>v!=null);
  const ticks=chartTicks(values,bars), low=ticks[0], high=ticks.at(-1);
  const unit=chartUnit(chart.yUnit), count=chart.labels.length;
  const longest=Math.max(...chart.axis.map(chartWidth));
  // Names that do not fit side by side get their own line, with the bars lying down.
  const flat=bars&&!/\bper\b|\bby (hour|day)\b/.test(chart.title)&&longest+10>(width-70)/count;
  // A single line has its highest and lowest value written above and below it.
  const marked=!bars&&chart.series.length===1, top=marked?44:26, bottom=marked?46:30;
  const left=flat?Math.min(longest+12,width*0.4):Math.max(...ticks.map(t=>chartWidth(chartNumber(t))))+14;
  const right=flat?70:18;
  const group=Math.min(24,flat?22:(width-left-right)/count/chart.series.length*0.75);
  const height=flat?top+bottom+count*(chart.series.length*(group+2)+14):320;
  const [wide,tall]=[width-left-right,height-top-bottom];
  const svg=chartFrame(chart,width,height);
  const along=v=>flat?left+(v-low)/(high-low)*wide:top+tall-(v-low)/(high-low)*tall;
  const start=chart.times&&Date.parse(chart.times[0]), span=chart.times&&Date.parse(chart.times.at(-1))-start;
  const slot=(flat?tall:wide)/count;
  const place=i=>chart.times?left+(Date.parse(chart.times[i])-start)/span*wide:(flat?top:left)+slot*(i+0.5);
  svg.append(chartNode('text',{x:0,y:13,class:'axis-name'},chartTitle(chart.yName,chart.yUnit)));
  // Every second tick when the figures would touch.
  const each=flat&&Math.max(...ticks.map(t=>chartWidth(chartNumber(t))))+16>wide/(ticks.length-1)?2:1;
  ticks.forEach((t,i)=>{
    const at=along(t);
    svg.append(chartNode('line',flat?{x1:at,x2:at,y1:top,y2:top+tall,class:t===0?'base':'grid'}:{x1:left,x2:left+wide,y1:at,y2:at,class:bars&&t===0?'base':'grid'}));
    if(i%each===0) svg.append(chartNode('text',flat?{x:at,y:height-10,'text-anchor':'middle'}:{x:left-8,y:at+4,'text-anchor':'end'},chartNumber(t)));
  });
  // Labels that fit, evenly spread.
  let end=-Infinity, before;
  chart.axis.forEach((text,i)=>{
    if(!text||text===before) return;
    const at=place(i), half=chartWidth(text)/2;
    if(flat) { svg.append(chartNode('text',{x:left-8,y:at+4,'text-anchor':'end'},text)); return; }
    const middle=Math.max(half,Math.min(width-half,at));
    if(middle-half<end+(count>12?18:6)) return;
    end=middle+half;
    before=text;
    svg.append(chartNode('text',{x:middle,y:height-9,'text-anchor':'middle'},text));
  });
  const cross=chartNode('line',{y1:top,y2:top+tall,class:'cross',visibility:'hidden'});
  const marks=chart.series.map(()=>[]), dots=[];
  // Every bar gets its value or none does, so that no single bar looks special.
  const written=chart.series.length===1&&(flat||count<=12&&values.every(v=>chartWidth(chartNumber(v))<slot-2));
  chart.series.forEach((series,s)=>{
    const color=chartColors[s];
    if(bars) series.values.forEach((v,i)=>{
      if(v==null) return;
      const side=place(i)+(s-chart.series.length/2)*(group+2)+1, zero=along(0), tipAt=along(v), size=Math.abs(tipAt-zero), r=Math.min(4,size,group/2), up=(flat?tipAt>=zero:tipAt<=zero)?1:-1;
      // Rounded at the value, square at zero.
      const path=flat?`M${zero},${side}H${tipAt-up*r}Q${tipAt},${side} ${tipAt},${side+r}V${side+group-r}Q${tipAt},${side+group} ${tipAt-up*r},${side+group}H${zero}Z`
        :`M${side},${zero}V${tipAt+up*r}Q${side},${tipAt} ${side+r},${tipAt}H${side+group-r}Q${side+group},${tipAt} ${side+group},${tipAt+up*r}V${zero}Z`;
      const bar=chartNode('path',{d:path,fill:color});
      marks[s][i]=bar;
      svg.append(bar);
      const text=chartNumber(v);
      if(written) svg.append(chartNode('text',flat?{x:tipAt+(up>0?6:-6),y:side+group/2+4,'text-anchor':up>0?'start':'end',class:'value'}:{x:side+group/2,y:tipAt+(up>0?-6:16),'text-anchor':'middle',class:'value'},text));
    });
    else {
      let path='', pen=false;
      series.values.forEach((v,i)=>{
        if(v==null) { pen=false; return; }
        const alone=!pen&&series.values[i+1]==null;
        path+=(pen?'L':'M')+place(i)+','+along(v)+(alone?'h0.01':'');
        pen=true;
      });
      svg.append(chartNode('path',{d:path,fill:'none',stroke:color,'stroke-width':2,'stroke-linejoin':'round','stroke-linecap':'round'}));
      // Few points are marked one by one, so that it is clear where the readings are.
      if(count<=31) series.values.forEach((v,i)=>{ if(v!=null) svg.append(chartNode('circle',{cx:place(i),cy:along(v),r:4,fill:color,class:'ring'})); });
      if(chart.series.length===1) {
        const known=series.values.map((v,i)=>[v,i]).filter(([v])=>v!=null);
        const best=known.reduce((a,b)=>b[0]>a[0]?b:a), worst=known.reduce((a,b)=>b[0]<a[0]?b:a);
        for(const [[v,i],below] of best[0]===worst[0]?[]:[[best,false],[worst,true]]) {
          const text=chartNumber(v)+unit, half=chartWidth(text)/2;
          svg.append(chartNode('circle',{cx:place(i),cy:along(v),r:4.5,fill:color,class:'ring'}),
            chartNode('text',{x:Math.max(left+half,Math.min(width-half-2,place(i))),y:along(v)+(below?19:-10),'text-anchor':'middle',class:'value'},text));
        }
      }
      const dot=chartNode('circle',{r:5,fill:color,class:'ring',visibility:'hidden'});
      dots.push(dot);
    }
  });
  svg.append(cross,...dots);
  let current=-1;
  const show=i=>{
    current=i;
    marks.forEach(line=>line.forEach((bar,n)=>bar?.classList.toggle('faded',i>=0&&n!==i)));
    if(i<0) { tip.hidden=true; cross.setAttribute('visibility','hidden'); dots.forEach(d=>d.setAttribute('visibility','hidden')); return; }
    const at=place(i), known=chart.series.map(s=>s.values[i]);
    if(!bars) { cross.setAttribute('x1',at); cross.setAttribute('x2',at); cross.setAttribute('visibility','visible'); }
    dots.forEach((d,s)=>{ if(known[s]!=null) { d.setAttribute('cx',at); d.setAttribute('cy',along(known[s])); } d.setAttribute('visibility',known[s]==null?'hidden':'visible'); });
    const highest=Math.max(...known.filter(v=>v!=null),bars?0:-Infinity);
    showTip(tip,plot,flat?along(highest):at,flat?at:Number.isFinite(highest)?along(highest):top+tall/2,chart.labels[i],
      known.some(v=>v!=null)?chart.series.map((s,n)=>({value:known[n]==null?chart.empty:chartNumber(known[n])+unit,name:s.name,color:chartColors[n]})):[]);
  };
  const nearest=e=>{
    const box=svg.getBoundingClientRect(), at=flat?e.clientY-box.top:e.clientX-box.left;
    return chart.labels.reduce((best,_,i)=>Math.abs(place(i)-at)<Math.abs(place(best)-at)?i:best,0);
  };
  svg.addEventListener('pointermove',e=>show(nearest(e)));
  svg.addEventListener('pointerleave',()=>show(-1));
  svg.addEventListener('blur',()=>show(-1));
  svg.addEventListener('keydown',e=>{
    const step={ArrowRight:1,ArrowDown:1,ArrowLeft:-1,ArrowUp:-1}[e.key];
    if(step) { e.preventDefault(); show(Math.max(0,Math.min(count-1,current<0?0:current+step))); }
    if(e.key==='Escape') show(-1);
  });
  return svg;
}

// Two measurements against each other: one dot per row.
function chartScatter(chart,width,plot,tip) {
  const points=chart.series.flatMap((s,i)=>s.points.map(p=>({...p,name:s.name,color:chartColors[i]})));
  const [xs,ys]=[chartTicks(points.map(p=>p.x),false),chartTicks(points.map(p=>p.y),false)];
  const height=360, top=26, bottom=50, right=18, left=Math.max(...ys.map(t=>chartWidth(chartNumber(t))))+14;
  const [wide,tall]=[width-left-right,height-top-bottom];
  const x=v=>left+(v-xs[0])/(xs.at(-1)-xs[0])*wide, y=v=>top+tall-(v-ys[0])/(ys.at(-1)-ys[0])*tall;
  const svg=chartFrame(chart,width,height);
  svg.append(chartNode('text',{x:0,y:13,class:'axis-name'},chartTitle(chart.yName,chart.yUnit)),
    chartNode('text',{x:left+wide,y:height-6,'text-anchor':'end',class:'axis-name'},chartTitle(chart.xName,chart.xUnit)));
  for(const t of ys) svg.append(chartNode('line',{x1:left,x2:left+wide,y1:y(t),y2:y(t),class:'grid'}),chartNode('text',{x:left-8,y:y(t)+4,'text-anchor':'end'},chartNumber(t)));
  for(const t of xs) svg.append(chartNode('line',{x1:x(t),x2:x(t),y1:top,y2:top+tall,class:'grid'}),chartNode('text',{x:x(t),y:top+tall+18,'text-anchor':'middle'},chartNumber(t)));
  for(const p of points) svg.append(chartNode('circle',{cx:x(p.x),cy:y(p.y),r:4,fill:p.color,class:'ring'}));
  const ring=chartNode('circle',{r:7,class:'chosen',visibility:'hidden'});
  svg.append(ring);
  const ordered=[...points].sort((a,b)=>a.x-b.x);
  let current=-1;
  const show=p=>{
    ring.setAttribute('visibility',p?'visible':'hidden');
    if(!p) { tip.hidden=true; return; }
    current=ordered.indexOf(p);
    ring.setAttribute('cx',x(p.x)); ring.setAttribute('cy',y(p.y));
    showTip(tip,plot,x(p.x),y(p.y),[p.name,p.label].filter(Boolean).join(', ')||'One point',
      [{value:chartNumber(p.y)+chartUnit(chart.yUnit),name:chart.yName,color:p.color},{value:chartNumber(p.x)+chartUnit(chart.xUnit),name:chart.xName,color:'transparent'}]);
  };
  svg.addEventListener('pointermove',e=>{
    const box=svg.getBoundingClientRect(), far=p=>Math.hypot(x(p.x)-(e.clientX-box.left),y(p.y)-(e.clientY-box.top));
    const near=ordered.reduce((a,b)=>far(b)<far(a)?b:a);
    show(far(near)<40?near:null);
  });
  svg.addEventListener('pointerleave',()=>show(null));
  svg.addEventListener('blur',()=>show(null));
  svg.addEventListener('keydown',e=>{
    const step={ArrowRight:1,ArrowDown:1,ArrowLeft:-1,ArrowUp:-1}[e.key];
    if(step) { e.preventDefault(); show(ordered[Math.max(0,Math.min(ordered.length-1,current<0?0:current+step))]); }
    if(e.key==='Escape') show(null);
  });
  return svg;
}
