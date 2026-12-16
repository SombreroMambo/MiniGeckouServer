// Generated from web/index.html by web/make_header.py - do not edit by hand.
#pragma once
static const char *const kWebPage[] = {
R"WEBPAGE(<!DOCTYPE html>
<html lang="en"><head>
<meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1,viewport-fit=cover">
<meta name="apple-mobile-web-app-capable" content="yes">
<meta name="apple-mobile-web-app-title" content="MIYABI Mini">
<title>MIYABI Mini</title>
<style>
:root{--bg:#121417;--card:#1c2026;--line:#2c323b;--text:#e8eaed;--dim:#9aa3ad;--acc:#c084fc;--ok:#4ade80;--bad:#f87171;--warn:#fbbf24}
*{box-sizing:border-box}
body{margin:0;background:var(--bg);color:var(--text);font:15px/1.4 -apple-system,system-ui,sans-serif;padding-bottom:70px}
header{position:sticky;top:0;z-index:5;background:var(--bg);border-bottom:1px solid var(--line);padding:10px 12px calc(8px);padding-top:max(10px,env(safe-area-inset-top))}
h1{font-size:17px;margin:0;display:flex;gap:8px;align-items:center}
h1 span{color:var(--acc)}
#status{font-size:12px;color:var(--dim);margin-top:2px}
.dot{display:inline-block;width:8px;height:8px;border-radius:50%;background:var(--dim);margin-right:5px}
.dot.on{background:var(--ok)}.dot.off{background:var(--bad)}
nav{position:fixed;bottom:0;left:0;right:0;display:flex;background:var(--card);border-top:1px solid var(--line);padding-bottom:env(safe-area-inset-bottom);z-index:5}
nav button{flex:1;background:none;border:0;color:var(--dim);padding:12px 0;font-size:14px;font-weight:600}
nav button.act{color:var(--acc)}
main{padding:10px 12px}
.tab{display:none}.tab.act{display:block}
input,textarea,select{width:100%;background:var(--card);color:var(--text);border:1px solid var(--line);border-radius:8px;padding:9px;font:inherit}
textarea{font-family:ui-monospace,Menlo,monospace;font-size:14px;min-height:170px}
.mono{font-family:ui-monospace,Menlo,monospace}
.btn{background:var(--acc);color:#1a1020;border:0;border-radius:8px;padding:9px 12px;font-weight:700;font-size:14px}
.btn.sec{background:var(--card);color:var(--text);border:1px solid var(--line)}
.btn.red{background:var(--bad);color:#200}
.row{display:flex;gap:8px;margin:8px 0;flex-wrap:wrap}
.row>*{flex:1}
.grp{margin:10px 0;border:1px solid var(--line);border-radius:10px;overflow:hidden}
.grp>summary{background:var(--card);padding:10px;font-weight:700;list-style:none;display:flex;justify-content:space-between}
.grp>summary::-webkit-details-marker{display:none}
.grp>summary small{color:var(--dim);font-weight:400}
.ch{display:flex;gap:10px;align-items:flex-start;padding:10px;border-top:1px solid var(--line)}
.ch .t{flex:1;min-width:0}
.ch .n{font-weight:600}
.ch .note{color:var(--dim);font-size:12px;margin-top:3px;display:none;white-space:pre-wrap}
.ch.open .note{display:block}
.ch .st{font-size:12px;margin-top:3px}
.sw{position:relative;width:50px;height:30px;flex:none}
.sw input{opacity:0;width:0;height:0}
.sw i{position:absolute;inset:0;background:#3a414b;border-radius:30px;transition:.15s}
.sw i:before{content:"";position:absolute;width:24px;height:24px;left:3px;top:3px;background:#fff;border-radius:50%;transition:.15s}
.sw input:checked+i{background:var(--ok)}
.sw input:checked+i:before{transform:translateX(20px)}
.sw input:disabled+i{opacity:.5}
.tag{font-size:11px;border:1px solid var(--line);border-radius:5px;padding:0 4px;color:var(--dim);margin-left:4px}
.ok{color:var(--ok)}.bad{color:var(--bad)}.warn{color:var(--warn)}.dim{color:var(--dim)}
#log{font-size:12px;white-space:pre-wrap;margin-top:8px}
table{width:100%;border-collapse:collapse;font-family:ui-monospace,Menlo,monospace;font-size:13px}
td{padding:6px 4px;border-bottom:1px solid var(--line)}
td.a{color:var(--dim)}
tr.chg td.v{color:var(--warn)}
#toast{position:fixed;left:12px;right:12px;bottom:80px;background:#000c;border:1px solid var(--line);border-radius:10px;padding:10px;display:none;z-index:9;font-size:14px}
.hint{color:var(--dim);font-size:12px}
</style>
</head><body>
<header>
  <h1>MIYABI <span>Mini</span></h1>
  <div id="status"><span class="dot" id="dot"></span><span id="stxt">Connecting...</span></div>
</header>
<main>
<!-- CHEATS -->
<section class="tab act" id="t-cheats">
  <div class="row">
    <input id="search" placeholder="Search cheats (name, group, note)">
  </div>
  <div class="row">
    <label class="btn sec" style="text-align:center">Import JSON<input id="imp" type="file" accept=".json,application/json" multiple hidden></label>
    <button class="btn sec" id="exp">Export</button>
    <button class="btn sec" id="clr">Delete all</button>
  </div>
  <label class="hint"><input type="checkbox" id="onlyGame" style="width:auto"> Only cheats for the game that is running</label>
  <div id="list"></div>
  <p class="hint" id="empty">No cheats yet. Tap <b>Import JSON</b> and pick your MIYABI cheat files (Files app).</p>
</section>
<!-- MULTI-WRITE -->
<section class="tab" id="t-mw">
  <p class="hint">One line per write: <span class="mono">ADDRESS VALUE</span>. Pointers like <span class="mono">[10B8CA20]+58</span>, values as hex, <span class="mono">#123</span> (number) or <span class="mono">2.0f</span> (float). Lines starting with # are skipped.</p>
  <textarea id="mwtext" spellcheck="false" autocapitalize="characters" autocorrect="off" placeholder="0C5BFE70 D321007C&#10;0C5BFE78 D3210080"></textarea>
  <div class="row">
    <button class="btn" id="mwgo">Write</button>
    <button class="btn sec" id="mwres">Restore originals</button>
  </div>
  <div id="log" class="mono"></div>
</section>
<!-- QUICK READ -->
<section class="tab" id="t-qr">
  <div class="row">
    <input id="qaddr" class="mono" placeholder="Address or [pointer]+offset" autocapitalize="characters" autocorrect="off">
  </div>
  <div class="row">
    <select id="qcount"><option value="1">1 word</option><option value="8" selected>8 words</option><option value="16">16 words</option><option value="32">32 words</option></select>
    <button class="btn" id="qgo">Read</button>
    <button class="btn sec" id="qauto">Auto: off</button>
  </div>
  <table id="qtab"></table>
  <p class="hint">Tap a row to write a new value there. Yellow = changed since the last read.</p>
</section>
</main>
<nav>
  <button data-t="cheats" class="act">Cheats</button>
  <button data-t="mw">Multi-write</button>
  <button data-t="qr">Quick read</button>
</nav>
<div id="toast"></div>
<script>
"use strict";
const $=s=>document.querySelector(s);
const KEY='miyabimini_cheats_v1', ORIG='miyabimini_orig_v1';
let cheats=[], origs={}, title='', busy=false, game='';
const openG=new Set();
try{cheats=JSON.parse(localStorage.getItem(KEY)||'[]')}catch(e){cheats=[]}
try{origs=JSON.parse(localStorage.getItem(ORIG)||'{}')}catch(e){origs={}}
function save(){try{localStorage.setItem(KEY,JSON.stringify(cheats));localStorage.setItem(ORIG,JSON.stringify(origs))}catch(e){toast('Could not save in this browser: '+e.message)}}
function toast(t,ms){const el=$('#toast');el.textContent=t;el.style.display='block';clearTimeout(toast.h);toast.h=setTimeout(()=>el.style.display='none',ms||3500)}
const H8=n=>(n>>>0).toString(16).toUpperCase().padStart(8,'0');

// ---------- talking to the Wii U (one request at a time)
let q=Promise.resolve();
function api(lines){
  const p=q.then(async()=>{
    const r=await fetch('/cmd',{method:'POST',body:lines.join('\n')+'\n',cache:'no-store'});
    if(!r.ok) throw new Error('HTTP '+r.status);
    return (await r.text()).split('\n').filter(x=>x.length);
  });
  q=p.catch(()=>{});
  return p;
}
async function ping(){
  try{
    const r=await api(['PING','TITLEINFO']);
    const m=(r[1]||'').match(/^OK TITLEINFO (\S+) PRODUCT=\S+ NAME=(.*)$/);
    title=m?m[1]:''; game=m?m[2]:'';
    $('#dot').className='dot on'; $('#stxt').textContent='Connected'+(game?' - '+game:'');
  }catch(e){$('#dot').className='dot off';$('#stxt').textContent='Not connected (is the game running?)'}
}

// ---------- parsing lines
function parseVal(v){
  v=v.trim();
  if(v[0]==='#'){const n=parseInt(v.slice(1),10);if(isNaN(n))throw new Error('bad number '+v);return H8(n)}
  if(/f$/i.test(v)&&v.includes('.')){const f=parseFloat(v);const b=new DataView(new ArrayBuffer(4));b.setFloat32(0,f);return H8(b.getUint32(0))}
  if(!/^[0-9A-Fa-f]{1,8}$/.test(v))throw new Error('bad value '+v);
  return v.toUpperCase().padStart(8,'0');
}
// "[[A]+8]+554" -> {base:A, offs:[8,554]}; plain "A" -> {base:A, offs:null}
function parseAddr(s){
  s=s.trim().toUpperCase();
  if(/^[0-9A-F]{1,8}$/.test(s))return{base:s.padStart(8,'0'),offs:null};
  const m=s.match(/^(\[+)([0-9A-F]{1,8})(.*)$/);
  if(!m)throw new Error('bad address '+s);
  const n=m[1].length, rest=m[3], offs=[];
  const re=/\]([+-][0-9A-F]+)?/g; let mm, used=0;
  while((mm=re.exec(rest))){offs.push(mm[1]?(mm[1][0]==='-'?'-':'')+mm[1].slice(1):'0');used=re.lastIndex}
  if(offs.length!==n||used!==rest.length)throw new Error('bad pointer '+s);
  return{base:m[2].padStart(8,'0'),offs};
}
function parseLines(text){
  const out=[];
  for(const raw of (text||'').split(/\r?\n/)){
    const l=raw.trim(); if(!l||l.startsWith('#')||l.startsWith('//'))continue;
    const p=l.split(/\s+/); if(p.length<2)throw new Error('bad line: '+l);
    out.push({src:l,addr:parseAddr(p[0]),val:parseVal(p[p.length-1])});
  }
  return out;
}
async function resolve(a){
  if(!a.offs)return a.base;
  const r=await api(['POINTER '+a.base+' '+a.offs.join(' ')]);
  const m=(r[0]||'').match(/^OK ([0-9A-F]{8}) ([0-9A-F-]{8})$/);
  if(!m||m[2]==='--------')throw new Error('pointer not valid now: '+(r[0]||''));
  return m[1];
}
// Write one line with read-back, up to 4 tries. Returns the real address.
async function writeLine(addr,val){
  let last='';
  for(let t=0;t<4;t++){
    const r=await api(['WRITE32 '+addr+' '+val]);
    last=r[0]||'';
    const m=last.match(/^OK WROTE ([0-9A-F]{8}) READBACK ([0-9A-F]{8})/);
    if(m&&m[2]===val)return true;
  }
  throw new Error(addr+' '+val+' failed: '+last);
}

// ---------- cheats
function cid(c){return (c.Group||'')+'|'+c.Name+'|'+(c.Lines||'').length}
function render(){
  const s=$('#search').value.trim().toLowerCase();
  const only=$('#onlyGame').checked;
  const groups={};
  cheats.forEach((c,i)=>{
    if(only&&c.Game&&title&&c.Game.toUpperCase()!==title.toUpperCase())return;
    if(s&&!((c.Name||'')+' '+(c.Group||'')+' '+(c.Note||'')).toLowerCase().includes(s))return;
    (groups[c.Group||'(no group)']=groups[c.Group||'(no group)']||[]).push(i);
  });
  const L=$('#list'); L.innerHTML='';
  $('#empty').style.display=cheats.length?'none':'block';
  Object.keys(groups).sort().forEach(g=>{
    const d=document.createElement('details'); d.className='grp'; if(s||openG.has(g))d.open=true;
    d.ontoggle=()=>{if(d.open)openG.add(g);else openG.delete(g)};
    const on=groups[g].filter(i=>cheats[i]._on).length;
    d.innerHTML='<summary><span></span><small>'+(on?on+' on · ':'')+groups[g].length+'</small></summary>';
    d.querySelector('summary span').textContent=g;
    groups[g].forEach(i=>{
      const c=cheats[i], el=document.createElement('div'); el.className='ch';
      el.innerHTML='<label class="sw"><input type="checkbox"><i></i></label><div class="t"><div class="n"></div><div class="st"></div><div class="note"></div></div>';
      el.querySelector('.n').textContent=c.Name;
      if(c.Mode==='Keep')el.querySelector('.n').insertAdjacentHTML('beforeend','<span class="tag">Keep</span>');
      el.querySelector('.note').textContent=c.Note||'';
      const st=el.querySelector('.st'); if(c._msg){st.textContent=c._msg;st.className='st '+(c._cls||'dim')}
      const cb=el.querySelector('input'); cb.checked=!!c._on;
      cb.onchange=()=>toggle(i,cb.checked);
      el.querySelector('.t').onclick=()=>el.classList.toggle('open');
      d.appendChild(el);
    });
    L.appendChild(d);
  });
}
async function toggle(i,on){
  const c=cheats[i];
  if(busy){toast('Wait, still writing...');render();return}
  busy=true; c._msg=on?'Writing...':'Turning off...'; c._cls='dim'; render();
  try{
    if(on){
      const lines=parseLines(c.Lines);
      const needOrig=!(c.OffLines||'').trim();
      const o=[];
      for(const L of lines){
        const a=await resolve(L.ad)WEBPAGE",
R"WEBPAGE(dr);
        if(needOrig){const r=await api(['READ32 '+a]);const m=(r[0]||'').match(/^OK ([0-9A-F]{8})/);if(!m)throw new Error('cannot read '+a);o.push(a+' '+m[1])}
      }
      if(needOrig){origs[cid(c)]=o.join('\n')}
      let n=0;
      for(const L of lines){
        const a=await resolve(L.addr);
        try{await writeLine(a,L.val)}catch(e){c._on=false;throw new Error('Stopped at line '+(n+1)+' of '+lines.length+': '+e.message+'. Lines after it were NOT written.')}
        n++;
      }
      c._on=true; c._msg='On ('+n+' lines written and checked)'; c._cls='ok';
    }else{
      let off=(c.OffLines||'').trim()?parseLines(c.OffLines):parseLines(origs[cid(c)]||'');
      if(!off.length)throw new Error('No off lines and no saved originals for this cheat.');
      off=off.slice().reverse(); // same as MIYABI: bottom line first
      let n=0;
      for(const L of off){
        const a=await resolve(L.addr);
        try{await writeLine(a,L.val)}catch(e){throw new Error('Stopped while turning off at line '+(n+1)+': '+e.message+'. Try again.')}
        n++;
      }
      c._on=false; c._msg='Off'; c._cls='dim';
    }
  }catch(e){c._msg=e.message;c._cls='bad';toast(e.message,6000)}
  busy=false; save(); render();
}
// Keep mode: re-write changed lines every 2 s while the page is open.
async function keepLoop(){
  if(!busy&&!document.hidden){
    for(const c of cheats){
      if(!c._on||c.Mode!=='Keep')continue;
      try{
        const lines=parseLines(c.Lines);
        const addrs=[];for(const L of lines)addrs.push(await resolve(L.addr));
        const r=await api(['READMANY '+addrs.join(' ')]);
        const v=(r[0]||'').split(' ').slice(1);
        for(let k=0;k<lines.length;k++)if(v[k]&&v[k]!=='--------'&&v[k]!==lines[k].val)await api(['WRITE32 '+addrs[k]+' '+lines[k].val]);
      }catch(e){}
    }
  }
  setTimeout(keepLoop,2000);
}
// On page load: a cheat counts as "on" only if all its lines are really in memory now.
async function checkLive(){
  for(const c of cheats){
    if(!c._on)continue;
    try{
      const lines=parseLines(c.Lines);
      const addrs=[];for(const L of lines)addrs.push(await resolve(L.addr));
      const r=await api(['READMANY '+addrs.join(' ')]);
      const v=(r[0]||'').split(' ').slice(1);
      c._on=lines.every((L,k)=>v[k]===L.val);
      c._msg=c._on?'On (checked in memory)':''; c._cls='ok';
    }catch(e){c._on=false;c._msg=''}
  }
  save(); render();
}
$('#imp').onchange=async e=>{
  let added=0,files=[...e.target.files];
  for(const f of files){
    try{
      let d=JSON.parse((await f.text()).replace(/^﻿/,''));
      if(!Array.isArray(d))d=d.Cheats||d.cheats||[];
      for(const c of d){
        if(!c||!c.Name||!c.Lines)continue;
        const x={Name:c.Name,Group:c.Group||'',Mode:c.Mode||'Once',Lines:c.Lines,OffLines:c.OffLines||'',Note:c.Note||'',Game:c.Game||''};
        const i=cheats.findIndex(y=>y.Name===x.Name&&y.Group===x.Group);
        if(i>=0){x._on=cheats[i]._on;cheats[i]=x}else{cheats.push(x);added++}
      }
    }catch(err){toast(f.name+': '+err.message,6000)}
  }
  e.target.value=''; save(); render(); toast(added+' new cheats imported from '+files.length+' file(s)');
};
$('#exp').onclick=()=>{
  const out=cheats.map(c=>({Enabled:false,Name:c.Name,Group:c.Group,Mode:c.Mode,Lines:c.Lines,OffLines:c.OffLines,Note:c.Note,Game:c.Game}));
  const a=document.createElement('a');a.href=URL.createObjectURL(new Blob([JSON.stringify(out,null,2)],{type:'application/json'}));a.download='Cheats_MiyabiMini.json';a.click();
};
$('#clr').onclick=()=>{if(confirm('Delete all cheats from this phone? (Nothing is written to the Wii U.)')){cheats=[];origs={};save();render()}};
$('#search').oninput=render; $('#onlyGame').onchange=render;

// ---------- multi-write
let mwOrig=[];
function log(t,cls){const d=document.createElement('div');d.textContent=t;if(cls)d.className=cls;$('#log').appendChild(d)}
$('#mwgo').onclick=async()=>{
  if(busy)return toast('Wait, still writing...');
  $('#log').innerHTML=''; let lines;
  try{lines=parseLines($('#mwtext').value)}catch(e){return log(e.message,'bad')}
  if(!lines.length)return log('Nothing to write.','warn');
  busy=true; mwOrig=[]; let ok=0;
  for(let k=0;k<lines.length;k++){
    const L=lines[k];
    try{
      const a=await resolve(L.addr);
      const r=await api(['READ32 '+a]); const m=(r[0]||'').match(/^OK ([0-9A-F]{8})/);
      if(m)mwOrig.push(a+' '+m[1]);
      await writeLine(a,L.val); ok++;
      log('OK   '+a+' '+L.val+(m?'   (was '+m[1]+')':''),'ok');
    }catch(e){
      log('FAIL '+L.src+'  '+e.message,'bad');
      for(let j=k+1;j<lines.length;j++)log('Not written (stopped after a failed line): '+lines[j].src,'warn');
      break;
    }
  }
  log('Done: OK='+ok+' of '+lines.length, ok===lines.length?'ok':'warn');
  busy=false;
};
$('#mwres').onclick=async()=>{
  if(busy)return toast('Wait, still writing...');
  if(!mwOrig.length)return toast('Nothing to restore (write something first).');
  busy=true; $('#log').innerHTML=''; let ok=0;
  for(const l of mwOrig.slice().reverse()){
    const [a,v]=l.split(' ');
    try{await writeLine(a,v);ok++;log('OK   '+a+' '+v,'ok')}catch(e){log('FAIL '+l+'  '+e.message,'bad')}
  }
  log('Restored '+ok+' of '+mwOrig.length,'ok'); busy=false;
};

// ---------- quick read
let qPrev={}, qTimer=null;
async function qread(){
  let a;
  try{a=await resolve(parseAddr($('#qaddr').value||'0'))}catch(e){$('#qtab').innerHTML='<tr><td class="bad">'+e.message+'</td></tr>';return}
  const base=parseInt(a,16)&~3, n=+$('#qcount').value, addrs=[];
  for(let k=0;k<n;k++)addrs.push(H8(base+k*4));
  let v;
  try{v=(await api(['READMANY '+addrs.join(' ')]))[0].split(' ').slice(1)}catch(e){$('#qtab').innerHTML='<tr><td class="bad">Not connected</td></tr>';return}
  const T=$('#qtab'); T.innerHTML='';
  addrs.forEach((ad,k)=>{
    const x=v[k]||'--------', tr=document.createElement('tr');
    let fl='';
    if(x!=='--------'){const b=new DataView(new ArrayBuffer(4));b.setUint32(0,parseInt(x,16));const f=b.getFloat32(0);if(isFinite(f)&&Math.abs(f)<1e9&&(Math.abs(f)>1e-6||f===0))fl=(+f.toPrecision(7)).toString()}
    if(qPrev[ad]!==undefined&&qPrev[ad]!==x)tr.className='chg';
    qPrev[ad]=x;
    tr.innerHTML='<td class="a"></td><td class="v"></td><td class="dim"></td>';
    tr.children[0].textContent=ad;tr.children[1].textContent=x;tr.children[2].textContent=fl;
    tr.onclick=async()=>{
      const nv=prompt('New value for '+ad+' (hex, #number or 1.5f):',x);
      if(nv===null)return;
      try{await writeLine(ad,parseVal(nv));toast('Written');qread()}catch(e){toast(e.message,6000)}
    };
    T.appendChild(tr);
  });
}
$('#qgo').onclick=()=>{qPrev={};qread()};
$('#qauto').onclick=()=>{
  if(qTimer){clearInterval(qTimer);qTimer=null;$('#qauto').textContent='Auto: off'}
  else{qTimer=setInterval(()=>{if(!document.hidden&&$('#t-qr').classList.contains('act'))qread()},1000);$('#qauto').textContent='Auto: on'}
};

// ---------- tabs + start
document.querySelectorAll('nav button').forEach(b=>b.onclick=()=>{
  document.querySelectorAll('nav button').forEach(x=>x.classList.toggle('act',x===b));
  document.querySelectorAll('.tab').forEach(t=>t.classList.toggle('act',t.id==='t-'+b.dataset.t));
});
render();
ping().then(checkLive);
setInterval(ping,15000);
keepLoop();
</script>
</body></html>
)WEBPAGE",
nullptr };
