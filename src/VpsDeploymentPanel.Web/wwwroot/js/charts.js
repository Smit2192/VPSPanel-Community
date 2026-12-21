(() => {
    'use strict';
    const instances = new Map();
    const finite = value => typeof value === 'number' && Number.isFinite(value) ? value : null;
    const percent = value => value == null ? '-' : value.toFixed(1) + '%';
    const rate = value => value == null ? '-' : value < 1024 ? value.toFixed(0) + ' B/s' : value < 1048576 ? (value / 1024).toFixed(1) + ' KB/s' : (value / 1048576).toFixed(1) + ' MB/s';
    function prepare(rows, series, bars) {
        const points = (rows || []).map(row => ({time:Date.parse(row.collectedAt),values:series.map(s => finite(s.value(row)))})).filter(p => Number.isFinite(p.time)).sort((a,b) => a.time-b.time);
        if (!bars || points.length <= 36) return points;
        const size = Math.ceil(points.length / 36), groups = [];
        for (let i=0;i<points.length;i+=size) {
            const bucket=points.slice(i,i+size);
            groups.push({time:bucket[0].time,end:bucket.at(-1).time,values:series.map((_,index) => {
                const valid=bucket.map(p=>p.values[index]).filter(v=>v!==null);
                return valid.length ? valid.reduce((a,b)=>a+b,0)/valid.length : null;
            })});
        }
        return groups;
    }
    function stateFor(canvas) {
        if (instances.has(canvas)) return instances.get(canvas);
        const tip=document.createElement('div');tip.className='chart-tooltip';tip.hidden=true;tip.setAttribute('role','status');
        const empty=document.createElement('div');empty.className='chart-empty';empty.textContent='No samples in this time range';empty.hidden=true;
        canvas.parentElement.append(tip,empty);canvas.tabIndex=0;canvas.setAttribute('role','img');
        const state={canvas,tip,empty,index:null,config:null,points:[]};instances.set(canvas,state);
        canvas.addEventListener('pointermove',event=>{
            if(!state.points.length || state.config.type==='ring')return;
            const rect=canvas.getBoundingClientRect(),x=event.clientX-rect.left;
            const target=state.start+Math.max(0,Math.min(1,(x-state.left)/state.plotWidth))*(state.end-state.start);
            state.index=state.points.reduce((best,p,i)=>Math.abs(p.time-target)<Math.abs(state.points[best].time-target)?i:best,0);draw(state);
        });
        const clear=()=>{state.index=null;draw(state);};canvas.addEventListener('pointerleave',clear);canvas.addEventListener('blur',clear);
        canvas.addEventListener('keydown',event=>{
            if(!state.points.length || state.config.type==='ring')return;
            if(event.key==='Escape'){clear();return;}
            if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
            event.preventDefault();state.index=event.key==='Home'?0:event.key==='End'?state.points.length-1:Math.max(0,Math.min(state.points.length-1,(state.index??-1)+(event.key==='ArrowLeft'?-1:1)));draw(state);
        });
        state.observer=new ResizeObserver(()=>draw(state));state.observer.observe(canvas.parentElement);
        return state;
    }
    function draw(state) {
        if(!state.config)return;
        const {canvas,config,tip,empty}=state,rect=canvas.getBoundingClientRect(),w=rect.width,h=rect.height;
        if(w<10 || h<10)return;
        const ratio=window.devicePixelRatio||1;canvas.width=Math.round(w*ratio);canvas.height=Math.round(h*ratio);
        const ctx=canvas.getContext('2d');ctx.scale(ratio,ratio);
        const css=getComputedStyle(document.documentElement),color=name=>css.getPropertyValue(name).trim();
        const ink=color('--ink'),muted=color('--muted'),grid=color('--chart-grid');
        const colors=(config.series||[]).map(s=>color(s.color));
        ctx.font='11px "Segoe UI",sans-serif';ctx.lineWidth=1;tip.hidden=true;
        if(config.type==='ring') {
            const value=finite(config.value),radius=Math.min(w*.32,h*.34),cx=w/2,cy=h/2;
            ctx.lineWidth=18;ctx.strokeStyle=grid;ctx.beginPath();ctx.arc(cx,cy,radius,0,Math.PI*2);ctx.stroke();
            if(value!==null){ctx.strokeStyle=color('--chart-blue');ctx.lineCap='round';ctx.beginPath();ctx.arc(cx,cy,radius,-Math.PI/2,-Math.PI/2+Math.max(0,Math.min(100,value))/100*Math.PI*2);ctx.stroke();}
            ctx.textAlign='center';ctx.fillStyle=ink;ctx.font='600 30px "Segoe UI",sans-serif';ctx.fillText(percent(value),cx,cy+3);
            ctx.fillStyle=muted;ctx.font='12px "Segoe UI",sans-serif';ctx.fillText(value===null?'No storage sample':'Storage used',cx,cy+27);
            canvas.setAttribute('aria-label','Root storage: '+percent(value)+' used');empty.hidden=true;return;
        }
        const points=state.points,hasData=points.some(p=>p.values.some(v=>v!==null));empty.hidden=hasData;
        const left=config.unit==='rate'?69:42,right=12,top=16,bottom=h-34,pw=w-left-right,ph=bottom-top;
        const start=points[0]?.time||0,end=points.at(-1)?.time||start;
        const inset=config.type==='bar'?Math.min(16,pw/Math.max(2,points.length)):0;
        Object.assign(state,{left:left+inset,plotWidth:pw-2*inset,start,end});
        const observed=points.reduce((max,p)=>p.values.reduce((value,v)=>v===null?value:Math.max(value,v),max),0),ceiling=config.max||Math.max(1,Math.ceil(observed*1.15));
        const format=config.unit==='rate'?rate:percent;
        const x=p=>left+inset+(end===start ? .5 : (p.time-start)/(end-start))*(pw-2*inset);
        const y=value=>bottom-Math.max(0,Math.min(ceiling,value))/ceiling*ph;
        ctx.textAlign='right';ctx.fillStyle=muted;
        for(let i=0;i<=4;i++) {const yy=top+ph*i/4;ctx.strokeStyle=grid;ctx.setLineDash([3,5]);ctx.beginPath();ctx.moveTo(left,yy);ctx.lineTo(w-right,yy);ctx.stroke();ctx.setLineDash([]);ctx.fillText(config.unit==='rate'?rate(ceiling*(1-i/4)):Math.round(ceiling*(1-i/4))+'%',left-9,yy+4);}
        if(!hasData){canvas.setAttribute('aria-label',config.label+'. No samples in this time range.');return;}
        const ticks=w<400?3:5;ctx.fillStyle=muted;ctx.textAlign='center';
        for(let i=0;i<ticks;i++){const time=start+(end-start)*i/(ticks-1),date=new Date(time);const label=end-start>86400000?date.toLocaleDateString(undefined,{month:'short',day:'numeric'}):date.toLocaleTimeString(undefined,{hour:'2-digit',minute:'2-digit'});ctx.textAlign=i===0?'left':i===ticks-1?'right':'center';ctx.fillText(label,left+pw*i/(ticks-1),h-9);}
        ctx.save();ctx.beginPath();ctx.rect(left-4,top-4,pw+8,ph+8);ctx.clip();
        config.series.forEach((series,index)=>{
            ctx.strokeStyle=colors[index];ctx.lineWidth=2.5;
            if(config.type==='bar') {
                const cell=pw/Math.max(1,points.length),bw=Math.max(1,Math.min(10,cell*.32));
                ctx.fillStyle=colors[index];
                points.forEach(p=>{const v=p.values[index];if(v===null)return;const xx=x(p)+(index-(config.series.length-1)/2)*(bw+2)-bw/2;ctx.beginPath();ctx.roundRect(xx,y(v),bw,bottom-y(v),[3,3,0,0]);ctx.fill();});return;
            }
            let segment=[];const paint=()=>{
                if(!segment.length)return;
                const path=new Path2D();path.moveTo(x(segment[0]),y(segment[0].values[index]));
                for(let i=1;i<segment.length;i++){const a=segment[i-1],b=segment[i],mid=(x(a)+x(b))/2;path.bezierCurveTo(mid,y(a.values[index]),mid,y(b.values[index]),x(b),y(b.values[index]));}
                if(config.type!=='line'){const fill=new Path2D(path);fill.lineTo(x(segment.at(-1)),bottom);fill.lineTo(x(segment[0]),bottom);fill.closePath();const gradient=ctx.createLinearGradient(0,top,0,bottom);gradient.addColorStop(0,colors[index]+'38');gradient.addColorStop(1,colors[index]+'00');ctx.fillStyle=gradient;ctx.fill(fill);}
                ctx.stroke(path);
                if(segment.length===1){ctx.fillStyle=colors[index];ctx.beginPath();ctx.arc(x(segment[0]),y(segment[0].values[index]),3,0,Math.PI*2);ctx.fill();}
                segment=[];
            };
            points.forEach(p=>{if(p.values[index]===null)paint();else segment.push(p);});paint();
        });
        ctx.restore();
        if(state.index!==null && points[state.index]) {
            const p=points[state.index],xx=x(p);ctx.strokeStyle=muted;ctx.setLineDash([3,4]);ctx.beginPath();ctx.moveTo(xx,top);ctx.lineTo(xx,bottom);ctx.stroke();ctx.setLineDash([]);
            config.series.forEach((s,i)=>{if(p.values[i]===null)return;ctx.fillStyle=colors[i];ctx.strokeStyle=color('--surface');ctx.lineWidth=2;ctx.beginPath();ctx.arc(xx,y(p.values[i]),4,0,Math.PI*2);ctx.fill();ctx.stroke();});
            tip.textContent=new Date(p.time).toLocaleString()+(p.end?' - '+new Date(p.end).toLocaleTimeString()+' (average)':'')+'\n'+config.series.map((s,i)=>s.name+': '+format(p.values[i])).join('\n');tip.hidden=false;
            tip.style.left=Math.max(0,Math.min(w-tip.offsetWidth-4,xx+12))+'px';tip.style.top='8px';
        }
        canvas.setAttribute('aria-label',config.label+'. '+points.length+' plotted samples. Use arrow keys to inspect values.');
    }
    window.VpsCharts={percent,rate,prepare,render(canvas,config){if(!canvas)return;const state=stateFor(canvas);state.config=config;state.points=prepare(config.rows,config.series||[],config.type==='bar');state.index=null;draw(state);}};
    window.VpsCharts.system=(data,ids)=>{
        const rows=data.points||[],render=(id,options)=>window.VpsCharts.render(document.getElementById(id),options);
        if(ids.resource)render(ids.resource,{label:'CPU and memory usage',type:'area',max:100,rows,series:[
            {name:'CPU',color:'--chart-blue',value:r=>r.cpuUsagePercent},
            {name:'Memory',color:'--chart-cyan',value:r=>r.memoryTotalBytes>0&&r.memoryUsedBytes!=null?r.memoryUsedBytes*100/r.memoryTotalBytes:null}]});
        if(ids.network)render(ids.network,{label:'Network throughput',type:'bar',unit:'rate',rows,series:[
            {name:'Received',color:'--chart-blue',value:r=>r.networkReceiveBytesPerSecond},{name:'Sent',color:'--chart-cyan',value:r=>r.networkSendBytesPerSecond}]});
        if(ids.disk)render(ids.disk,{label:'Root storage usage',type:'area',max:100,rows,series:[{name:'Used',color:'--chart-amber',value:r=>r.diskUsagePercent}]});
        if(ids.ring)render(ids.ring,{type:'ring',value:data.latest?.diskUsagePercent});
    };
    window.addEventListener('panel:themechange',()=>instances.forEach(draw));
    window.addEventListener('pagehide',event=>{if(event.persisted)return;instances.forEach(s=>s.observer.disconnect());instances.clear();});
})();
