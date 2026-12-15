const fs = require("node:fs"), vm = require("node:vm"), assert = require("node:assert/strict");
const scripts = ["page", "content"].map(n => fs.readFileSync(require('node:path').join(__dirname, '../chrome', n+'.js'), "utf8"));
let now=0, seq=0, timers=new Map();
function tick(ms) {
 const until=now+ms;
 for (;;) {
   const next=[...timers].filter(([,t])=>t.at<=until).sort((a,b)=>a[1].at-b[1].at)[0];
   if (!next) break;
   timers.delete(next[0]);now=next[1].at;next[1].fn();
 }
 now=until;
}
function simulate(host) {
  const win = new EventTarget(), doc = new EventTarget(), elements=[], ports=[], log=[];
  win.top=win;doc.title="Page title - YouTube";doc.querySelectorAll=()=>elements;
  const session={playbackState:"none",metadata:null,setActionHandler(){},setPositionState(){}};
  class Media extends EventTarget{
    constructor(){super();Object.assign(this,{currentSrc:"blob:media",paused:true,readyState:4,currentTime:0,volume:1,played:{length:0},duration:180,playbackRate:1});}
    play(){this.paused=false;this.dispatchEvent(new Event('play'));this.played.length=1;this.dispatchEvent(new Event('playing'));return this.result=Promise.resolve();}
    pause(){this.paused=true;this.dispatchEvent(new Event('pause'));}
    closest(){return host.endsWith("youtube.com");}
  }
  class Video extends Media{}
  const runtime = {id:"test",connect(o) {
   assert.equal(o.name,"media");
   const port={onMessage:{addListener(cb){port.rx=cb;}},onDisconnect:{addListener(cb){port.lost=cb;}},
   disconnect(){port.disconnected=true;},postMessage(m){assert(!port.disconnected);log.push(m);}};
   ports.push(port);return port;
  }};
  const common={window:win,CustomEvent,performance:{now:()=>now},setTimeout(fn,delay){timers.set(++seq,{at:now+delay,fn});return seq;},clearTimeout(i){timers.delete(i);}};
  const main=vm.createContext({...common,document:doc,navigator:{mediaSession:session},location:{hostname:host},HTMLMediaElement:Media,HTMLVideoElement:Video});
  const isolated=vm.createContext({...common,document:doc,chrome:{runtime}});
  const inject=()=>{vm.runInContext(scripts[0],main);vm.runInContext(scripts[1],isolated);};
  inject();
  return {win,doc,session,elements,ports,log,Media,Video,inject};
}
(async()=>{
 const a=simulate("vk.com"), b=simulate("www.youtube.com");
 tick(4000);
 assert(!a.ports.length && !b.ports.length,"nonmedia");
 const music = new a.Media();
 a.session.metadata={title:"Track A",artist:"Artist A",artwork:[{src:"https://private"}]};
 let next=0;a.session.setActionHandler("nexttrack",()=>next++);
 assert.equal(music.play(),music.result);
 const video=new b.Video();b.elements.push(video);
 video.currentTime=83;
 b.session.metadata={title:"Cached"};
 b.session.playbackState="paused";
 b.session.setActionHandler("play",()=>{});
 b.doc.dispatchEvent(new Event("visibilitychange"));tick(400);
 assert(!b.ports.length,"restored YouTube offset is not playback");
 video.paused=false;
 video.readyState=0;
 b.session.playbackState="playing";
 b.session.setActionHandler("pause",()=>{});
 b.doc.dispatchEvent(new Event("visibilitychange"));tick(400);
 assert(!b.ports.length,"pending autoplay and cached metadata do not count as playback");
 video.readyState=4;
 b.session.metadata=null;
 video.play();
 tick(200);
 assert.equal(a.ports.length,1);assert.equal(b.ports.length,1);
 assert.equal(a.log.at(-1).title,"Track A");assert.equal(a.log.at(-1).artist,"Artist A");assert(a.log.at(-1).canNext);
 assert(b.log.at(-1).video);assert.equal(b.log.at(-1).title,"Page title");
 assert(!JSON.stringify(a.log).includes("private"));
 a.inject();tick(500);assert.equal(a.ports.length,1);
 const cmd=async (action,request,position)=>{a.ports.at(-1).rx({type:"command",action,position,request});await new Promise(setImmediate);tick(300);assert(a.log.some(m=>m.type==="result"&&m.request===request&&m.ok===true));};
 await cmd("seek",1,100);assert.equal(music.currentTime,100);
 await cmd("next",2);assert.equal(next,1);
 await cmd("pause",3);assert(music.paused && !video.paused);
 a.ports[0].lost();tick(36000);assert.equal(a.ports.length,2);assert(!a.log.at(-1).playing);
 const n=a.log.length;
 for (const data of [{type:"command",action:"seek",request:4,position:1},{type:"result",request:777,ok:true},{type:"remove",id:"someone-else"}])
   a.win.dispatchEvent(new CustomEvent("HaloTaskbarLyrics:media:v2",{detail:JSON.stringify(data)}));
 assert.equal(a.log.length,n);
 a.win.dispatchEvent(new CustomEvent("HaloTaskbarLyrics:media:v2",{detail:JSON.stringify({type:"state",title:"safe",id:"evil",site:"bad",action:"launch",rate:1e90,position:-5,canPlay:"true"})}));
 tick(200);
 const safe=a.log.at(-1);assert.equal(safe.title,"safe");assert.equal(safe.position,0);assert.equal(safe.rate,1);assert(!safe.canPlay && !safe.id && !safe.site && !safe.action);
 await cmd("play",5);assert(!music.paused);tick(2100);assert(a.log.at(-1).playing);
 video.pause(); tick(500);assert(!b.ports.at(-1).disconnected,"ordinary pause");
 b.doc.dispatchEvent(new Event("freeze"));tick(500);assert(b.ports.at(-1).disconnected);
 b.doc.dispatchEvent(new Event("resume"));tick(500);assert.equal(b.ports.length,2);
 video.play=()=>Promise.reject(new Error("blocked"));
 b.ports.at(-1).rx({type:"command",action:"play",request:12});
 await new Promise(setImmediate);tick(500);
 assert(b.ports.at(-1).disconnected,"failed resume hidden until actual playback");
 delete video.play;video.play();tick(500);assert.equal(b.ports.length,3);
 video.pause();video.played.length=0;video.dispatchEvent(new Event("emptied"));tick(500);
 assert(b.ports.at(-1).disconnected,"old track does not keep replacement alive");
 a.win.dispatchEvent(new Event("pagehide"));tick(1000);assert(a.ports.at(-1).disconnected);
 a.win.dispatchEvent(new Event("pageshow"));tick(1000);assert.equal(a.ports.length,3);
 music.ended=true;music.dispatchEvent(new Event("ended"));tick(500);assert(a.ports.at(-1).disconnected);
 console.log("OK VK, YouTube, restored/preloaded tabs, play failure, pause/seek, freeze, BFCache and end");
})().catch(e=>{console.error(e);process.exitCode=1;});
