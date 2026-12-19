/* 广东北江中学校园漫游 | UI, input, same-origin or independent WebSocket, Unity Web bridge. */
(() => {
"use strict";
const $ = id => document.getElementById(id);
const $$ = selector => Array.from(document.querySelectorAll(selector));
const show = (id,visible=true) => { (typeof id==="string"?$(id):id).hidden=!visible; };
const write = (id,text) => { const el=typeof id==="string"?$(id):id; if(el.textContent!==String(text))el.textContent=text; };
const button = label => {const e=document.createElement("button");e.type="button";e.textContent=label;return e;};
const part = (tag,label="",css) => {const n=document.createElement(tag);n.textContent=label;if(css)n.className=css;return n;};
const clamp=(x,a,b)=>Math.max(a,Math.min(b,x));
const now=()=>performance.now();
const two=n=>String(n).padStart(2,"0");
const cfg=window.CAMPUS_CONFIG||{}, canvas=$("campus");
const root = new URL(cfg.assetRoot||"./",document.baseURI);
const file = path => new URL(path,root).href;
let phase="lobby",panel="",mode="walk",myName="",self=0,room="",available=false;
let chat=false,composing=false,tab=false,pinned=false,gesture=false,dead=false,mute=false;
let ws=null,endpoint="",entered=false,retry=0,joinTimer=0,retryTimer=0,lastRx=0;
let intent="",chosen=0,places=[],world=null,stats=null,lastStatus=0,lastFrame=0,limit=128;
let roster=[],me=null,blocked=new Set(),tags=new Map(),rows=new Map(),toastTimer,player,engineBoot=false;
let bootPromise,loadingValue=0,graphics="",firstIntro=true,scene=0,changing=0,needRetry=false;
const touch=matchMedia("(pointer: coarse)").matches || (navigator.maxTouchPoints>0 && !matchMedia("(any-pointer:fine)").matches);
document.body.classList.toggle("touch",touch);
const sceneList=[["正门","cover.webp"],["勤进楼","WebAssets/terrace.webp"],["电教楼","WebAssets/dome.webp"],["校园全景","WebAssets/overview.webp"]];
const palette=["#137865","#3567a7","#ca5434","#357f90","#785c9a","#b77b25","#486454","#af435f"];
const modes={walk:"和平漫游",spark:"星光互动",single:"单人漫游"};
const descriptions={walk:"与朋友一起探索校园，随时按 T 聊天。",spark:"近距离释放星光，收集三次星光后自动重生。",single:"独自漫游校园，可从地图前往公共地标。"};
const prefs={quality:touch?1:2,sensitivity:75,volume:45,bob:!matchMedia("(prefers-reduced-motion:reduce)").matches,debug:false};
try{
  const v=JSON.parse(localStorage.getItem("beijiang.walk.3")||"{}");
  if(Number.isInteger(v.quality))prefs.quality=clamp(v.quality,0,3);
  if(Number.isFinite(v.sensitivity))prefs.sensitivity=clamp(v.sensitivity,15,185);
  if(Number.isFinite(v.volume))prefs.volume=clamp(v.volume,0,100);
  for(const key of ["bob","debug"])if(typeof v[key]==="boolean")prefs[key]=v[key];
  $("nickname").value=sessionStorage.getItem("beijiang.nick")||"";
}catch{}
function toast(text,ms=2900){
  write("toast",text);show("toast");clearTimeout(toastTimer);
  toastTimer=setTimeout(()=>show("toast",false),ms);
}
function changeScene(by){
  const generation=++changing;
  scene=(scene+by+sceneList.length)%sceneList.length;
  const [name,src]=sceneList[scene],a=$("coverA"),b=$("coverB");
  const to=b.style.opacity==="1"?a:b;
  to.onload=()=>{
    if(generation!==changing)return;
    to.style.opacity="1";(to===a?b:a).style.opacity="0";
    write("sceneTitle",name);write("sceneNo",two(scene+1)+" / "+two(sceneList.length));
  };
  to.onerror=()=>toast("校园画面暂时无法载入");
  to.src=file(src);
}
$("next").onclick=()=>changeScene(1);
$("back").onclick=()=>changeScene(-1);
function viewPhase(next){
  phase=next;
  $("app").dataset.phase=next;
  show("lobby",next==="lobby"||next==="loading");show("hud",next==="playing"||next==="lost");
  show("entry",next==="lobby");show("loading",next==="loading");
  document.body.classList.toggle("single",mode==="single");
}
function choose(which){
  if(which!=="single"&&!endpoint)return;
  if(which==="spark"&&(document.querySelector('[data-room="spark"]').disabled))return;
  mode=which;
  $$("#rooms button").forEach(b=>b.setAttribute("aria-pressed",b.dataset.room===mode));
  write("modeNote",descriptions[mode]);
  $("nickname").placeholder=mode==="single"?"漫游昵称（可选）":"输入漫游昵称";
  write("entryError","");
}
$$("#rooms button").forEach(b=>b.addEventListener("click",()=>choose(b.dataset.room)));
function welcome(label,green=false){
  $("welcomeStatus").classList.toggle("connected",green);
  write($("welcomeStatus").querySelector("span"),label);
}
function countName(){
  write("counter",Array.from($("nickname").value.trim()).length+" / 14");
}
$("nickname").addEventListener("input",countName);countName();
async function startup(){
  $("enter").disabled=true;
  if(location.protocol==="file:"){
    welcome("需要 HTTP 服务");write("entryError","请运行项目中的“启动校园”，再从浏览器进入。");
    return;
  }
  let spark=cfg.enableSpark!==false;
  try{
    const res=await fetch(file("WebAssets/destinations.json"),{cache:"no-cache",signal:AbortSignal.timeout(8000)});
    if(!res.ok)throw Error("地图索引 "+res.status);
    places=await res.json();makePlan();
    const server=cfg.multiplayerUrl??"auto";
    if(server==="auto"&&res.headers.get("X-Beijiang-Protocol")==="3"){
      const u=new URL("/ws",root);
      u.protocol=location.protocol==="https:"?"wss:":"ws:";endpoint=u.href;
      try{
        const r=await fetch(new URL("/api/status",root),{cache:"no-store",signal:AbortSignal.timeout(3000)});
        if(r.ok){
          const count=await r.json();
          if(count.protocol===3){
            available=true;spark=spark&&count.sparkEnabled;
            welcome(count.online?count.online+" 人在线":"房间可用",true);
          }
        }
      }catch{}
    }else if(server&&server!=="auto"){
      endpoint=cloudURL(server);
    }
  }catch(e){
    console.warn("Campus setup",e.message);
    toast("导览或联机配置暂不可用，仍可单人进入。",4300);
  }
  document.querySelector('[data-room="walk"]').disabled=!endpoint;
  document.querySelector('[data-room="spark"]').disabled=!endpoint||!spark;
  if(!available)welcome(endpoint?"进入时连接房间":"单人模式",false);
  choose(endpoint?"walk":"single");$("enter").disabled=false;
  if(endpoint)void warmRoom();
}

// All sounds are synthesized locally. No microphone access or external audio requests.
let ctx,mainVolume,noise;
function audioReady(){
  if(!window.AudioContext)return;
  try{
    if(!ctx){
      ctx=new AudioContext();mainVolume=ctx.createGain();mainVolume.connect(ctx.destination);
      noise=ctx.createBuffer(1,Math.round(ctx.sampleRate*.16),ctx.sampleRate);
      const data=noise.getChannelData(0);
      for(let i=0;i<data.length;i++)data[i]=(Math.random()*2-1)*(1-i/data.length);
    }
    if(ctx.state==="suspended")ctx.resume().catch(()=>{});
    mainVolume.gain.value=mute?0:prefs.volume/100;
  }catch{ctx=null;}
}
function tone(freq,duration=.19,vol=.074,delay=0,type="sine"){
  if(!ctx||ctx.state!=="running"||mute||document.hidden||!prefs.volume)return;
  const t=ctx.currentTime+delay,o=ctx.createOscillator(),g=ctx.createGain();
  o.type=type;o.frequency.value=freq;g.gain.setValueAtTime(.0001,t);
  g.gain.linearRampToValueAtTime(vol,t+.012);g.gain.exponentialRampToValueAtTime(.0001,t+duration);
  o.connect(g);g.connect(mainVolume);o.start(t);o.stop(t+duration+.01);
}
function foot(speed){
  if(!ctx||ctx.state!=="running"||mute||document.hidden||!prefs.volume)return;
  const o=ctx.createBufferSource(),f=ctx.createBiquadFilter(),g=ctx.createGain();
  o.buffer=noise;o.playbackRate.value=(speed==="walk"?1.1:.87)+Math.random()*.25;
  f.type="lowpass";f.frequency.value=speed==="jump"?1250:640+Math.random()*280;
  const t=ctx.currentTime;
  g.gain.value=speed==="run"?.29:.195;g.gain.exponentialRampToValueAtTime(.0001,t+.151);
  o.connect(f);f.connect(g);g.connect(mainVolume);o.start();
  tone(speed==="run"?88:102,.114,.039);
}
function command(object){
  if(player&&engineBoot)player.SendMessage("Campus","Network",typeof object==="string"?object:JSON.stringify(object));
}
function settings(save=true){
  if(save)try{localStorage.setItem("beijiang.walk.3",JSON.stringify(prefs));}catch{}
  for(const key of ["volume","sensitivity"])$(key).value=prefs[key];
  for(const key of ["bob","debug"])$(key).checked=prefs[key];
  $$("#quality button").forEach((b,i)=>b.setAttribute("aria-pressed",i===prefs.quality));
  write("qualityHint",["缩短可见距离，使用烘焙阴影。","适中视距，保留近处动态阴影。","完整分辨率，柔和阴影与双重采样。","更远视距与四重采样，适合独立显卡。"][prefs.quality]);
  write("lookValue",(prefs.sensitivity/75).toFixed(2)+" ×");
  write("volumeValue",prefs.volume+"%");
  const sound=document.querySelector('[data-act="audio"]');
  const quiet=mute||!prefs.volume;
  sound.querySelector("use").setAttribute("href",quiet?"#quiet":"#sound");
  sound.setAttribute("aria-label",sound.title=quiet?"开启声音":"静音");
  if(mainVolume)mainVolume.gain.value=mute?0:prefs.volume/100;
  show("diag",prefs.debug);
}
$$("#quality button").forEach((b,i)=>{b.onclick=()=>{prefs.quality=i;settings();command({t:"quality",value:i});};});
$("sensitivity").oninput=e=>{prefs.sensitivity=Number(e.target.value);settings();};
$("volume").oninput=e=>{prefs.volume=Number(e.target.value);mute=false;audioReady();settings();};
$("volume").onchange=()=>tone(523);
$("bob").onchange=e=>{prefs.bob=e.target.checked;settings();command({t:"motion",value:prefs.bob?1:0});};
$("debug").onchange=e=>{prefs.debug=e.target.checked;settings();};
settings(false);


// Keyboard capture is scoped to the game. Chat, including Chinese IME composition, owns the keyboard.
let dx=0,dy=0,drag=-1,dragX=0,dragY=0,padID=-1,ax=0,az=0,run=false;
let keys=new Set(),hop=false,returning=false,escAt=0,ignoreUnlock=false,canLock=true;
const isLocked=()=>document.pointerLockElement===canvas;
const active=()=>phase==="playing"&&entered&&!chat&&!panel&&!pinned&&!dead&&!document.hidden;
const inControl=()=>active()&&(touch||gesture||isLocked());
function halt(){
  keys.clear();hop=false;dx=dy=ax=az=0;drag=-1;padID=-1;run=false;
  $("tapRun").classList.remove("held");$("pad").firstElementChild.style.transform="";
  if(phase==="playing"){send({t:"halt"});command({t:"hold"});}
}
function release(){
  gesture=false;show("capture",false);
  if(isLocked()){ignoreUnlock=true;document.exitPointerLock();}
}
function take(){
  if(!active())return;
  canvas.focus({preventScroll:true});
  show("capture",false);gesture=true;ignoreUnlock=false;
  if(touch||isLocked()||!canLock||!canvas.requestPointerLock)return;
  try{const promise=canvas.requestPointerLock();if(promise)promise.catch(()=>{});}catch{dragHint();}
}
function dragHint(){
  if(!active())return;
  canLock=false;
  gesture=true;
  toast("请按住画面拖动转向。可在恢复漫游后再次尝试锁定鼠标。",3200);
}
document.addEventListener("pointerlockerror",dragHint);
document.addEventListener("pointerlockchange",()=>{
  if(isLocked()){
    if(!active()){release();return;}
    gesture=true;ignoreUnlock=false;show("capture",false);
  }else{
    if(ignoreUnlock){ignoreUnlock=false;return;}
    if(phase==="playing"&&!chat&&!panel&&!pinned&&now()-escAt>180)openPanel("pause");
  }
});
function invertModal(){
  show("mask",!!panel||pinned);show("panels",!!panel&&!pinned);
  $$("#panels .panel").forEach(el=>show(el,el.id===panel+"Panel"));
  show("roster",pinned||tab);show("closeRoster",pinned);
  $("lobby").inert=!!panel||pinned;
  $("hud").inert=!!panel||pinned;
}
function openPanel(id){
  if(chat)closeChat(false);
  if(phase==="playing"){
    halt();release();tab=pinned=false;
    write("pauseInfo",myName+" · "+modes[mode]+(room?" · 房间仍在运行":""));
  }
  panel=id;
  if(id==="map")updatePlan();
  invertModal();
  const focus=$(id+"Panel")?.querySelector("button:not([disabled])");
  if(focus)focus.focus({preventScroll:true});
}
function resume(activation=true){
  panel="";pinned=tab=false;
  invertModal();
  if(phase!=="playing")return;
  if(activation){canLock=true;take();}
  else{
    gesture=touch;
    show("capture",!touch&&!isLocked());canvas.focus({preventScroll:true});
  }
}
function closePanel(){
  if(phase==="lost"||panel==="connection")return;
  if(pinned){pinned=false;if(panel)invertModal();else resume();return;}
  if(phase==="playing"&&panel!=="pause")openPanel("pause");
  else resume();
}
function openRoster(sticky){
  if(mode==="single"||!self)return;
  if(sticky){
    if(chat)closeChat(false);
    halt();release();pinned=true;
  }else tab=true;
  renderRoster();invertModal();
}
$("closeRoster").onclick=closePanel;
$("capture").onclick=take;
document.addEventListener("click",e=>{
  const target=e.target.closest("[data-act]");if(!target||target.disabled)return;
  switch(target.dataset.act){
    case "pause":case "settings":case "help":case "map":openPanel(target.dataset.act);break;
    case "home":moveTo(0,true);break;
    case "members":openRoster(true);break;
    case "close":closePanel();break;
    case "chat":openChat();break;
    case "resume":resume();break;
    case "exit":exitRoom();break;
    case "full":
      if(!document.fullscreenEnabled){toast("当前浏览器不支持全屏");break;}
      (document.fullscreenElement?document.exitFullscreen():$("app").requestFullscreen()).catch(()=>toast("无法切换全屏"));
      break;
    case "audio":
      if(!prefs.volume){prefs.volume=45;mute=false;}else mute=!mute;
      audioReady();settings();tone(523);break;
  }
});
const controls={KeyW:1,KeyS:2,KeyA:4,KeyD:8,ShiftLeft:16,ShiftRight:16};
window.addEventListener("keydown",e=>{
  if(e.metaKey||e.altKey||e.ctrlKey)return;
  if(e.isComposing||composing||e.keyCode===229)return;
  if(chat){
    if(e.code==="Escape"){e.preventDefault();e.stopPropagation();closeChat(true);}
    return;
  }
  if(e.code==="Escape"){
    if(e.repeat)return;
    escAt=now();e.preventDefault();
    if(pinned||panel)closePanel();
    else if(phase==="playing")openPanel("pause");
    else if(phase==="loading")exitRoom();
    return;
  }
  if(panel||pinned){
    if(e.code==="KeyM"&&panel==="map"&&!e.repeat){e.preventDefault();resume();}
    return;
  }
  if(phase!=="playing"||e.target.closest("input,textarea"))return;
  if(e.code==="Tab"){
    e.preventDefault();e.stopPropagation();
    if(!e.repeat&&!tab)openRoster(false);
    return;
  }
  if(e.code==="KeyT"||e.code==="Enter"){
    if(e.target.closest("button")&&e.code==="Enter")return;
    e.preventDefault();
    if(!e.repeat)openChat();
    return;
  }
  if(e.code==="KeyM"){
    e.preventDefault();if(!e.repeat)openPanel("map");return;
  }
  if(e.code==="Space"||controls[e.code]){
    e.preventDefault();e.stopPropagation();
    if(!active())return;
    gesture=true;show("capture",false);
    if(e.code==="Space"){if(!e.repeat)hop=true;}
    else keys.add(e.code);
  }
},true);
window.addEventListener("keyup",e=>{
  keys.delete(e.code);
  if(e.code==="Tab"&&tab){e.preventDefault();tab=false;invertModal();}
},true);
window.addEventListener("blur",()=>{
  composing=false;tab=false;
  if(phase==="playing"){
    halt();invertModal();
    if(!pinned&&!panel&&!chat&&isLocked())openPanel("pause");
  }
});
document.addEventListener("visibilitychange",()=>{
  if(document.hidden&&phase==="playing"){halt();if(!pinned&&!panel&&!chat)openPanel("pause");}
  if(!document.hidden&&room&&lastRx&&now()-lastRx>20000)ws?.close();
});
// Canvas camera drag already uses Pointer Events. Keep a second, legacy engine
// touch callback out of the WebAssembly input path. Leave DOM controls and scrolling intact.
for (const t of ["touchstart","touchmove","touchend","touchcancel"]) {
  window.addEventListener(t,e=>{if(e.target===canvas)e.stopImmediatePropagation();},{capture:true,passive:true});
}
canvas.addEventListener("contextmenu",e=>e.preventDefault());
canvas.addEventListener("pointerdown",e=>{
  if(e.button!==0||phase!=="playing")return;
  if(chat){closeChat(true);return;}
  if(!active())return;
  if(isLocked()){pulse();return;}
  drag=e.pointerId;dragX=e.clientX;dragY=e.clientY;
  if(touch||!canvas.requestPointerLock)canvas.setPointerCapture(drag);
  take();
  if(!touch&&mode==="spark"&&(!canLock||!canvas.requestPointerLock))pulse();
});
canvas.addEventListener("pointermove",e=>{
  if(!active()||isLocked()||drag!==e.pointerId)return;
  const mul=touch?1.68:1;
  dx+=(e.clientX-dragX)*mul;dy+=(e.clientY-dragY)*mul;
  dragX=e.clientX;dragY=e.clientY;
});
const stopDrag=e=>{if(e.pointerId===drag)drag=-1;};
window.addEventListener("pointerup",stopDrag);
window.addEventListener("pointercancel",stopDrag);
document.addEventListener("mousemove",e=>{
  if(!isLocked()||!active())return;
  if(Math.abs(e.movementX)<820&&Math.abs(e.movementY)<820){dx+=e.movementX;dy+=e.movementY;}
},true);
const pad=$("pad");
function padMove(e){
  if(e.pointerId!==padID)return;
  const r=pad.getBoundingClientRect(),x=e.clientX-r.x-r.width/2,z=r.y+r.height/2-e.clientY;
  const length=Math.max(43,Math.hypot(x,z));
  ax=x/length;az=z/length;
  pad.firstElementChild.style.transform="translate("+ax*39+"px,"+(-az*39)+"px)";
}
pad.onpointerdown=e=>{e.preventDefault();padID=e.pointerId;pad.setPointerCapture(padID);padMove(e);};
pad.onpointermove=padMove;
pad.onpointerup=pad.onpointercancel=e=>{
  if(padID===e.pointerId){ax=az=0;padID=-1;pad.firstElementChild.style.transform="";}
};
$("tapJump").onpointerdown=e=>{e.preventDefault();if(active())hop=true;};
$("tapRun").onclick=()=>{run=!run;$("tapRun").classList.toggle("held",run);};
$("tapWave").onclick=()=>pulse();


// Chat history and the ephemeral overlay are distinct. Remote strings are always text nodes.
function message(text,name="",id=0,notice=false){
  if(id&&blocked.has(id))return;
  function line(){
    const e=part("div","",!name?notice?"system notice":"system":id===self?"mine":"other");
    if(name)e.append(part("strong",name));
    e.append(document.createTextNode(text));return e;
  }
  const log=$("messages"),nearBottom=log.scrollTop+log.clientHeight>=log.scrollHeight-34;
  log.append(line());
  while(log.childNodes.length>140)log.firstChild.remove();
  if(nearBottom||!chat)log.scrollTop=log.scrollHeight;
  if(!chat){
    const t=$("ticker"),n=line();t.append(n);
    while(t.childNodes.length>5)t.firstChild.remove();
    setTimeout(()=>{n.style.opacity="0";setTimeout(()=>n.remove(),510);},notice?6900:8500);
  }
}
function openChat(){
  if(mode==="single"){toast("单人模式没有房间聊天");return;}
  if(!self||chat||panel||pinned)return;
  halt();chat=true;tab=false;invertModal();release();
  show("chat");$("chat").classList.add("active");show("chatForm");
  show("ticker",false);$("messages").scrollTop=$("messages").scrollHeight;
  $("chatInput").focus({preventScroll:true});countText();
}
function closeChat(activate){
  chat=false;composing=false;
  $("chatInput").blur();$("chatInput").value="";
  show("chat",false);show("chatForm",false);$("chat").classList.remove("active");
  show("ticker");
  if(activate)take();
}
function countText(){
  const n=Array.from($("chatInput").value).length;
  write("chatCount",n+" / "+limit);$("chatCount").style.color=n>limit?"#ffbf9d":"";
}
$("chatInput").oninput=countText;
$("chatInput").oncompositionstart=()=>{composing=true;};
$("chatInput").oncompositionend=()=>{composing=false;countText();};
$("chatForm").onsubmit=e=>{
  e.preventDefault();
  if(composing||!chat)return;
  const text=$("chatInput").value.trim();
  if(Array.from(text).length>limit){toast("每条消息最多 "+limit+" 字");return;}
  if(text&&!send({t:"say",text})){toast("消息未送达，正在检查连接");return;}
  closeChat(true);
};
function renderRoster(){
  write("rosterMode",modes[mode]);write("rosterCount",roster.length);
  write("rosterNote",pinned?"屏蔽只影响此设备本次会话的聊天。":"松开 Tab 收起 · 可在漫游菜单中屏蔽聊天");
  for(const [id,row] of rows)if(!roster.some(p=>p.id===id)){row.remove();rows.delete(id);}
  for(const p of roster){
    let row=rows.get(p.id);
    if(!row){
      row=part("div","",p.id===self?"self":"peer");
      const image=part("i",Array.from(p.name)[0]);image.style.backgroundColor=palette[p.id%palette.length];
      const label=part("strong",p.name+(p.id===self?"（我）":""));
      row.dataset.id=p.id;row.title="会话 ID "+p.id;
      row.append(image,label,part("span","","health"),part("small"));
      if(p.id!==self){
        const mutePlayer=button("屏蔽");
        mutePlayer.onclick=()=>{
          if(blocked.has(p.id))blocked.delete(p.id);else blocked.add(p.id);
          renderRoster();
        };
        row.append(mutePlayer);
      }
      rows.set(p.id,row);$("rows").append(row);
    }
    write(row.children[2],mode==="spark"?"✦".repeat(clamp(p.hp,0,3)):"");
    write(row.children[3],p.ping?p.ping+" ms":"测量中");
    if(row.children[4]){
      show(row.children[4],pinned);
      write(row.children[4],blocked.has(p.id)?"取消屏蔽":"屏蔽");
    }
  }
}
function frame(list){
  roster=list;
  const own=list.find(p=>p.id===self);
  if(!own)return;
  me=own;lastFrame=now();
  const before=dead;dead=!!(own.hp===0||own.dead>0);
  if(dead&&!before)halt();
  if(before&&!dead&&!panel&&!chat&&!pinned&&!isLocked()&&!touch)show("capture");
  write("peerCount",list.length);write("ping",own.ping?own.ping+" ms":"…");
  if(tab||pinned)renderRoster();
  for(const [id,node] of tags)if(!list.some(p=>p.id===id)){node.remove();tags.delete(id);}
  for(const p of list){
    if(p.id===self)continue;
    if(!tags.has(p.id)){
      const label=part("span",p.name);label.append(part("small"));label.hidden=true;
      label.dataset.id=p.id;$("labels").append(label);tags.set(p.id,label);
    }
    const node=tags.get(p.id);
    write(node.lastChild,mode==="spark"?"✦".repeat(clamp(p.hp,0,3)):"");
  }
  if(mode==="spark"){
    for(const [i,icon] of Array.from($("hearts").children).entries())icon.classList.toggle("empty",i>=own.hp);
    show("respawn",dead);
    if(dead)write($("respawn").querySelector("span"),Math.max(.1,own.dead).toFixed(1)+" 秒后回到正门");
    const shield=own.shield>0;
    write("shield",shield?"保护 "+Math.ceil(own.shield)+" 秒":"");
    write("pulseHint",shield||dead?"":own.cool>0?own.cool.toFixed(1)+" 秒":touch?"点星光":"左键 · 星光");
    const wave=$("waveRing");
    wave.style.setProperty("--cool",clamp((1-own.cool/.875)*100,0,100)+"%");
    wave.className=dead||shield?"":own.cool>0?"sending":"ready";
  }
}
let lastPulse=-1000;
function pulse(){
  if(!active()||mode!=="spark"||!me||dead||me.shield>0||now()-lastPulse<824)return;
  lastPulse=now();send({t:"pulse"});
}
function spark(e){
  const flash=css=>{const v=$("vignette");v.className="";void v.offsetWidth;v.className=css;};
  if(self===e.id){
    tone(659,.22,.1);tone(988,.22,.055,.055);
    if(e.target){
      flash("success");
      const name=roster.find(p=>p.id===e.target)?.name||"另一位向导";
      toast("星光触及 "+name+"　"+e.hp+" / 3",1250);
    }
  }
  if(self===e.target){flash("hit");tone(392,.37,.12);tone(330,.36,.089,.093);}
}


// Anchors are presentation hints. The server resolves the destination index on its own map.
const mapOrder=[0,8,1,6,23,9,2,3,24,25,4,22,15,7,14,13,10,11,12,26,16,19,5,27,17,18,20,21,31,32,33,34,35,36];
const mainMarks=new Set([0,8,1,6,9,3,4,24,7,14,10,12,26,5,27,16]);
const markerNodes=new Map(),placeNodes=new Map();
function coords(element,pos){
  element.style.left=clamp((pos.x+64)/736*100,1,99)+"%";
  element.style.top=clamp((pos.z+469)/520*100,1,99)+"%";
}
function selectPlace(index,scroll=false){
  chosen=index;
  const selected=places[index], point=selected?.group??index;
  show("bridgeLevels",selected?.group===22);
  for(const b of $("pairs").children)b.setAttribute("aria-pressed",Number(b.dataset.place)===index);
  for(const [id,b] of markerNodes){
    b.setAttribute("aria-pressed",point===id);
    show(b,mainMarks.has(id)||id===point);
  }
  for(const [id,b] of placeNodes)b.setAttribute("aria-pressed",point===id);
  if(scroll)placeNodes.get(point)?.scrollIntoView({block:"nearest"});
  if(places.length)write($("travel").querySelector("span"),mode==="spark"?"互动房仅供查看":"前往"+places[index].name);
  $("travel").disabled=mode==="spark"||!places.length;
}
function makePlan(){
  if(!places?.length)return;
  mapOrder.forEach((id,n)=>{
    const p=places[id];if(!p)return;
    const m=button(String(n+1)),b=button(p.group===22?"高三楼连廊":p.name);b.prepend(part("span",two(n+1)));
    m.className="landmark";m.title=p.group===22?"高三楼连廊":p.name;m.setAttribute("aria-label",m.title);
    coords(m,p);$("markers").append(m);$("places").append(b);
    markerNodes.set(id,m);placeNodes.set(id,b);
    m.onclick=()=>selectPlace(id,true);
    b.onclick=()=>selectPlace(id);
    b.ondblclick=()=>{if(mode!=="spark")moveTo(id);};
  });
  for(const [index,p] of places.entries()){
    if(p.group!==22)continue;
    const item=button(p.assembly+"层 → "+p.senior+"层");
    item.type="button";
    item.dataset.place=index;
    item.setAttribute("aria-label","综合楼"+p.assembly+"层到高三楼"+p.senior+"层");
    item.onclick=()=>selectPlace(index);$("pairs").append(item);
  }
  selectPlace(0);
}
function updatePlan(){
  if(!places.length){write($("travel").querySelector("span"),"未载入地标");$("travel").disabled=true;return;}
  if(stats){
    coords($("here"),stats);$("here").firstElementChild.style.transform="rotate("+stats.yaw+"deg)";
    let best=Infinity;
    for(const [index,p] of places.entries()){
      const d=(p.x-stats.x)**2+(p.z-stats.z)**2+(Number.isFinite(p.y)?(p.y-stats.y)**2:0);
      if(d<best){best=d;chosen=index;}
    }
  }
  selectPlace(chosen);
  requestAnimationFrame(()=>placeNodes.get(places[chosen]?.group??chosen)?.scrollIntoView({block:"center"}));
}
let travelAt=0;
function moveTo(id,home=false){
  if(phase!=="playing"||dead||(!home&&mode==="spark"))return;
  if(mode!=="single"&&now()<travelAt){toast("请稍候再切换地点");return;}
  if(mode==="single")command({t:"travel",place:id});
  else{
    if(!send(home?{t:"home"}:{t:"travel",place:id})){toast("房间连接暂不可用");return;}
    travelAt=now()+(home?2800:2300);
  }
  resume();
}
$("travel").onclick=()=>moveTo(chosen);

// WebSocket lifecycle, without sending movement, chat or identity data to third parties.
function send(data){
  if(!ws||ws.readyState!==WebSocket.OPEN||ws.bufferedAmount>65536)return false;
  ws.send(JSON.stringify(data));return true;
}
function clearPeers(){
  me=null;self=0;dead=false;room="";lastRx=0;lastFrame=0;travelAt=0;roster=[];
  lastPulse=-1000;
  rows.clear();tags.clear();$("labels").replaceChildren();$("rows").replaceChildren();
  write("peerCount",0);write("ping","");show("respawn",false);
  $("waveRing").className="";
}
function disconnect(){
  ++joinEpoch;
  clearTimeout(joinTimer);clearTimeout(retryTimer);
  if(ws){const old=ws;ws=null;old.onclose=old.onmessage=old.onerror=old.onopen=null;old.close();}
  clearPeers();
}
function lost(text,manual=false){
  const inside=phase==="playing"||phase==="lost";
  disconnect();entered=false;
  if(!inside){loadingError(text,false);return;}
  halt();release();command({t:"lost"});
  if(chat)closeChat(false);tab=pinned=false;
  viewPhase("lost");openPanel("connection");
  write("connectionTitle","房间连接已中断");$("rejoin").disabled=false;
  const max=clamp(Number(cfg.maxReconnects??4),0,10);
  if(!manual&&retry<max&&!document.hidden){
    const ms=[1600,3100,5200,8200][Math.min(retry,3)];
    retry++;
    write("reason",text+"　"+Math.ceil(ms*.001)+" 秒后自动重连（"+retry+" / "+max+"）。");
    retryTimer=setTimeout(()=>connect(true),ms);
  }else write("reason",text+"　可以重新连接，或切换到单人漫游。");
}
function openSocket(rejoin=false){
  disconnect();
  if(rejoin){
    $("rejoin").disabled=true;write("reason","正在重新加入房间…");
  }else progress(.975,"正在加入"+modes[mode],"正在与服务器确认昵称和出生位置。");
  if(!endpoint){lost("尚未配置房间地址。",true);return;}
  let socket;
  try{socket=ws=new WebSocket(endpoint);}catch{lost("请检查服务器地址和 HTTPS 设置。",true);return;}
  joinTimer=setTimeout(()=>{if(ws===socket&&!self)lost("房间响应超时。");},11000);
  socket.onopen=()=>send({t:"join",protocol:3,room:mode,name:myName});
  socket.onmessage=ev=>{
    if(socket!==ws)return;
    lastRx=now();
    let data;
    try{data=JSON.parse(ev.data);}catch{return;}
    switch(data.t){
      case "hello":
        if(data.protocol!==3||data.room!==mode){lost("房间版本不匹配。",true);return;}
        clearTimeout(joinTimer);retry=0;
        self=data.id;room=data.room;myName=data.name;limit=data.limit||128;
        $("chatInput").maxLength=limit*2;
        command(ev.data);
        frame([data.me]);enterWorld(rejoin);
        break;
      case "frame":if(self){frame(data.players);command(ev.data);}break;
      case "ping":send({t:"pong",n:data.n});break;
      case "say":
        message(data.text,data.name,data.id);
        if(data.id!==self&&!blocked.has(data.id))tone(740,.131,.036);
        break;
      case "join":case "leave":
        message((data.id===self?"你":data.name)+(data.t==="join"?" 加入了房间":" 离开了房间"));
        break;
      case "note":message(data.text,"",0,true);toast(data.text);break;
      case "pulse":command(ev.data);spark(data);break;
      case "spawn":
        if(data.id===self&&dead){tone(523);tone(659,.24,.08,.08);tone(784,.24,.07,.16);}
        break;
      case "reject":lost(data.text,true);break;
    }
  };
  socket.onclose=()=>{if(ws===socket)lost("与服务器的连接已断开。");};
  socket.onerror=()=>{}; // close always follows a failed handshake
}
setInterval(()=>{
  if(room&&!document.hidden&&lastRx&&now()-lastRx>13000)lost("暂时收不到房间数据。");
},2500);
$("rejoin").onclick=()=>{retry=0;connect(true);};
$("playAlone").onclick=()=>{
  disconnect();choose("single");blocked.clear();command({t:"single",place:0});enterWorld(false);
};
window.addEventListener("pagehide",()=>{if(ws)ws.close(1000,"Bye");});
window.addEventListener("pageshow",e=>{if(e.persisted&&phase==="lost")connect(true);});
function enterWorld(rejoin){
  entered=true;show("toast",false);show("vitals",mode==="spark");show("tapWave",mode==="spark");
  show("northeast");show("reticle");show("loading",false);
  viewPhase("playing");resume(false);
  tone(392,.18,.08);tone(523,.27,.061,.074);
  if(firstIntro){
    const hint=$("onboard");show(hint);hint.style.opacity="1";
    setTimeout(()=>{hint.style.opacity="0";},7300);setTimeout(()=>show(hint,false),7950);
    firstIntro=false;
  }else show("onboard",false);
  if(rejoin)toast("已恢复连接，回到正门。");
  if(mode==="spark")message("左键释放星光，光环消失后可以互动。","",0,true);
}
function exitRoom(){
  intent="";halt();disconnect();entered=false;
  if(chat)closeChat(false);
  release();tab=pinned=false;panel="";invertModal();
  blocked.clear();$("messages").replaceChildren();$("ticker").replaceChildren();
  command({t:"reset"});viewPhase("lobby");
  show("toast",false);write("entryError","");$("nickname").value=myName;countName();retry=0;
  if(endpoint)welcome("可加入房间",available);
}


// Unity starts once. Subsequent visits use the same scene and already downloaded sections.
function progress(value,heading,note=""){
  if(phase!=="loading")return;
  loadingValue=Math.max(loadingValue,clamp(value,0,1));
  write("loadText",heading);write("loadNote",note);
  $("progress").value=loadingValue;write("percent",Math.floor(100*loadingValue)+"%");
}
function loadingError(reason,reload=false){
  intent="";write("loadText","暂时无法进入");write("loadNote",reason);
  const action=$("loadAction");show(action);
  write(action,reload?"重新载入":"单人进入校园");
  action.onclick=()=>{
    if(reload){location.reload();return;}
    disconnect();choose("single");command({t:"single",place:0});enterWorld(false);
  };
}
function boot(){
  if(bootPromise)return bootPromise;
  bootPromise=new Promise((resolve,reject)=>{
    const script=document.createElement("script");
    script.src=file("Build/Web.loader.js");
    script.onerror=()=>reject(Error("找不到 Unity 加载器，请检查 Build 目录和网站根路径。"));
    script.onload=async()=>{
      let dataURL;
      try{
        dataURL=await obtainDataURL();
        const options={
          dataUrl:dataURL,
          frameworkUrl:file("Build/Web.framework.js.unityweb"),
          codeUrl:file("Build/Web.wasm.unityweb"),
          streamingAssetsUrl:file("StreamingAssets"),
          companyName:"Beijiang Walk",productName:"北江中学 · 校园漫游",productVersion:"1.0.0",
          matchWebGLToCanvasSize:true,devicePixelRatio:Math.min(window.devicePixelRatio||1,touch?1.15:1.65),
          showBanner:(text,type)=>{
            if(type==="error"){
              console.error("Unity",text);
              if(phase==="loading")loadingError("图形引擎启动失败，请检查资源、浏览器和显卡加速。",true);
              else toast("渲染遇到错误，请刷新页面。");
            }else if(type==="warning")console.warn("Unity",text);
          }
        };
        player=await window.createUnityInstance(canvas,options,v=>{
          if(!engineBoot)progress(.445+v*.265,v>.9?"正在启动渲染器":"正在载入校园","首次进入需要下载场景材质和运行文件。");
        });
        resolve(player);
      }catch(err){reject(Error(typeof err==="string"?err:err?.message||"Unity 启动失败"));}
      finally{if(dataURL)URL.revokeObjectURL(dataURL);}
    };
    document.head.append(script);
  });
  return bootPromise;
}
let configured=false;
function configure(){
  if(engineBoot&&player&&!configured){
    configured=true;command({t:"quality",value:prefs.quality});command({t:"motion",value:prefs.bob?1:0});
  }
}
function loadGround(){
  if(phase!=="loading"||intent!=="terrain"||!engineBoot||!player||!stats)return;
  if(needRetry)return;
  if((stats.flags&64)===0){
    progress(.72+.24*stats.progress,"正在载入正门","周边建筑与道路　"+Math.round(stats.progress*100)+"%");
    return;
  }
  intent="room";
  if(mode==="single"){command({t:"single",place:0});enterWorld(false);}
  else connect();
}
$("entry").onsubmit=async e=>{
  e.preventDefault();if(phase!=="lobby"||panel||$("enter").disabled)return;
  const value=$("nickname").value.normalize("NFKC").trim().replace(/\s+/gu," ");
  myName=value||"漫游者"+Math.floor(1000+Math.random()*9000);
  if(Array.from(myName).length>14||!/^[\p{L}\p{Nd}_· -]+$/u.test(myName)){
    write("entryError","请用 1 至 14 个汉字、字母、数字或短横线。");$("nickname").focus();return;
  }
  try{sessionStorage.setItem("beijiang.nick",myName);}catch{}
  $("nickname").blur();audioReady();tone(440);retry=0;needRetry=false;loadingValue=0;
  show("loadAction",false);show("toast",false);viewPhase("loading");intent="terrain";
  progress(.02,"正在准备校园","检查 WebGL 2 与本地缓存。");
  try{
    await boot();
    configure();loadGround();
  }catch(ex){
    console.error(ex);
    if(phase==="loading")loadingError("浏览器未能加载 Unity。请确认开启硬件加速，并从 HTTP 或 HTTPS 访问完整站点。",true);
  }
};
$("cancelLoad").onclick=exitRoom;
function bridgeEvent(action,text){
  if(action==="boot"){
    graphics=text;engineBoot=true;queueMicrotask(configure);
  }else if(action==="destination"){
    if(phase==="playing"&&text)toast(text,1650);
  }else if(action==="step")foot(text);
  else if(action==="error"){
    if(phase==="loading"){
      needRetry=true;write("loadNote",text);
      const act=$("loadAction");show(act);write(act,"重试区域加载");
      act.onclick=()=>{needRetry=false;show(act,false);command({t:"retry"});};
    }else toast(text,5500);
  }
}
function status(x,y,z,yaw,pitch,flags,progressValue,cells,tris,pending,errors,label,fps){
  stats={x,y,z,yaw,pitch,flags,progress:progressValue,cells,tris,pending,errors,label,fps};
  lastStatus=now();
  if(phase==="loading")queueMicrotask(loadGround);
  if(phase!=="playing")return;
  const name=label&&label.length<22?label.replace(/_/g," "):"校园漫游";
  write("location",name);
  if(panel==="map"){coords($("here"),stats);$("here").firstElementChild.style.transform="rotate("+yaw+"deg)";}
  if(prefs.debug)write("diag",Math.round(fps)+" FPS   "+cells+" 个区块   "+Math.round(tris/1000)+" k 面\n"+
    "待载入 "+pending+"   重试 "+errors+"   "+(flags&64?"就绪":"加载 "+Math.floor(100*progressValue)+"%"));
  if(!(flags&64))show("reticle",false);else show("reticle",!dead);
}
window.beijiang=Object.freeze({
  event:bridgeEvent,
  read(){
    if(!inControl()){hop=false;return 0;}
    let bits=64|(run?16:0)|(hop?32:0);hop=false;
    for(const key of keys)bits|=controls[key]||0;
    return bits;
  },
  axis(axis){
    if(axis===0||axis===1){
      const amount=axis===0?dx:dy;
      if(axis===0)dx=0;else dy=0;
      return inControl()?amount*prefs.sensitivity*.00152:0;
    }
    return inControl()?(axis===2?ax:az):0;
  },
  motion(seq,a,f,yaw,pitch,actions){
    if(!self||!inControl())return;
    send({t:"in",seq,a,f,yaw,pitch,run:!!(actions&1),jump:!!(actions&2)});
  },
  label(id,x,y,alpha){
    const tag=tags.get(id);if(!tag)return;
    tag.hidden=alpha<.02;
    if(alpha>=.02){tag.style.left=(100*x)+"%";tag.style.top=(100*y)+"%";tag.style.opacity=alpha;}
  },
  status,
  // Read-only instrumentation for the local acceptance suite. No incoming commands, chat or credentials.
  diagnostics(){return {phase,panel,mode,online:!!room,chat,pointer:isLocked(),control:inControl(),
    id:self,players:roster.map(p=>({...p})),stats:stats&&{...stats},age:now()-lastStatus,
    frameAge:now()-lastFrame,quality:prefs.quality,graphics};}
});
canvas.addEventListener("webglcontextlost",()=>toast("显卡上下文已中断，请等待恢复或刷新页面。",7000));
// For the separate Pages site only. URLs are supplied by the owner, never taken from query parameters.
const publishedPhysics = "287441d873a08201";
const chunks = [{"name":"campus-00-713067b69c.bin","bytes":6291456,"sha256":"713067b69cc1b435c3bff1fef5165d01567598a0ff77252d900474090446391e"},{"name":"campus-01-6968f3a124.bin","bytes":6291456,"sha256":"6968f3a124cf201cd0888512929dfa6db288e3fb852e25f5ede50909795b448b"},{"name":"campus-02-c924923134.bin","bytes":6291456,"sha256":"c92492313419c595b68e0e0a4f0931d693c622728d6b1f4fd6a6709a5d1138fe"},{"name":"campus-03-f9d52999a4.bin","bytes":6291456,"sha256":"f9d52999a489291d6989aaf0dbb3355ddf321ebdee259b89bb8ee2d128a69e3b"},{"name":"campus-04-8fc1e20731.bin","bytes":5372331,"sha256":"8fc1e2073111a11ded1cdd836d2f9085794d4c1e5b4c47e3fb167d5b4f05d0df"}];
let wakeJob=null,readyAt=0,readyStatus=null,joinEpoch=0;
const pauseMs=ms=>new Promise(resolve=>setTimeout(resolve,ms));
function cloudURL(raw) {
  const url=new URL(raw.trim());
  if(!["https:","wss:"].includes(url.protocol)||url.username||url.password||url.search||url.hash||
     !["/","/ws","/ws/"].includes(url.pathname)) throw Error("请填联机服务的 HTTPS 根地址。");
  url.protocol="wss:";url.pathname="/ws";return url.href;
}
function warmRoom(){
  if(!endpoint)return Promise.resolve(null);
  if(readyStatus&&now()-readyAt<15000)return Promise.resolve(readyStatus);
  if(wakeJob)return wakeJob;
  const statusURL=new URL("/api/status",endpoint);statusURL.protocol="https:";
  const start=now();
  welcome("正在唤醒房间");
  wakeJob=(async()=>{
    for(let i=0;now()-start<110000;i++){
      try{
        const response=await fetch(statusURL,{cache:"no-store",credentials:"omit",referrerPolicy:"no-referrer",
          signal:AbortSignal.timeout(Math.max(500,Math.min(16000,110000-(now()-start))))});
        if(response.ok&&response.headers.get("content-type")?.includes("application/json")){
          const body=await response.json();
          if(body.protocol!==3||response.headers.get("X-Beijiang-Map")!==publishedPhysics){
            welcome("房间待更新");
            return {failure:"房间版本与校园地图不同。请等待部署完成后刷新，或先单人进入。"};
          }
          readyStatus=body;readyAt=now();available=true;
          document.querySelector('[data-room="spark"]').disabled=!body.sparkEnabled||cfg.enableSpark===false;
          if(mode==="spark"&&!body.sparkEnabled&&phase==="lobby")choose("walk");
          welcome(body.online?body.online+" 人在线":"房间可用",true);
          return body;
        }
      }catch{}
      await pauseMs(Math.min(5500,1350+i*850));
    }
    available=false;welcome("房间暂时离线");
    return {failure:"暂时无法连接房间。可先单人漫游，或返回入口重试。"};
  })().finally(()=>{wakeJob=null});
  return wakeJob;
}
async function connect(rejoin=false){
  if(!endpoint){lost("请先配置联机服务器。",true);return;}
  const ticket=++joinEpoch;
  if(rejoin){
    readyAt=-1e9;$("rejoin").disabled=true;
    write("reason","正在恢复房间，服务休眠后可能需要约一分钟。");
  }else{
    progress(.972,"正在连接"+modes[mode],"服务休眠后可能需要约一分钟。你也可以先单人漫游。");
    const btn=$("loadAction");write(btn,"先单人进入");show(btn);
    btn.onclick=()=>{disconnect();choose("single");command({t:"single",place:0});enterWorld(false);};
  }
  const status=await warmRoom();
  if(ticket!==joinEpoch || (rejoin?phase!=="lost":phase!=="loading"||intent!=="room"))return;
  show("loadAction",false);
  if(!status||status.failure){lost(status?.failure||"房间尚未就绪",true);return;}
  if(mode==="spark"&&!status.sparkEnabled){lost("星光互动已关闭，请返回选择和平漫游。",true);return;}
  openSocket(rejoin);
}
// Split only the large data file. Keep each original campus cell independently streamable.
async function obtainDataURL(){
  const pieces=new Array(chunks.length);
  let done=0,serial=0;
  async function next(){
    for(;;){
      const index=serial++;
      if(index>=chunks.length)return;
      const part=chunks[index];
      for(let tryNo=0;;tryNo++){
        try{
          const res=await fetch(file("Build/"+part.name),{cache:tryNo?"reload":"default",signal:AbortSignal.timeout(120000)});
          if(!res.ok)throw Error("校园数据分片 "+res.status);
          const buffer=await res.arrayBuffer();
          if(buffer.byteLength!==part.bytes)throw Error("分片大小不完整");
          if(globalThis.crypto?.subtle){
            const digest=await crypto.subtle.digest("SHA-256",buffer);
            const hex=Array.from(new Uint8Array(digest),x=>x.toString(16).padStart(2,"0")).join("");
            if(hex!==part.sha256)throw Error("分片校验失败");
          }
          pieces[index]=buffer;done++;
          progress(.035+.41*done/chunks.length,"正在载入校园材质",done+" / "+chunks.length+" 个数据分片");
          break;
        }catch(error){if(tryNo===2)throw error;await pauseMs(500*(tryNo+1));}
      }
    }
  }
  await Promise.all([next(),next(),next()]);
  let packed=new Blob(pieces,{type:"application/octet-stream"});
  pieces.length=0;
  if(typeof DecompressionStream==="function"){
    packed=await new Response(packed.stream().pipeThrough(new DecompressionStream("gzip"))).blob();
  }
  return URL.createObjectURL(packed);
}

viewPhase("lobby");startup();
})();

