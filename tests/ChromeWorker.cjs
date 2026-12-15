const assert = require("node:assert/strict");
const crypto = require("node:crypto");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const manifest = require("../chrome/manifest.json");
const registration = require("../com.heyokay.halotaskbarlyrics.json");
const id = crypto.createHash('sha256').update(Buffer.from(manifest.key, 'base64')).digest('hex')
  .slice(0,32).replace(/./g, c => String.fromCharCode(97+parseInt(c,16)));
assert.deepEqual(registration.allowed_origins, ['chrome-extension://'+id+'/']);
const event = () => ({addListener(fn) {this.fire=fn;}});
const pipe = () => ({
  sent:[], onDisconnect:event(), onMessage:event(),
  postMessage(data) {this.sent.push(data);},
  disconnect() {this.done=true;this.onDisconnect.fire?.();}
});
const host = pipe();
const chrome = {
  runtime:{
    id, onConnect:event(), onMessage:event(),onInstalled:event(),
    getManifest:()=>manifest, connectNative(name) {assert.equal(name,registration.name);return host;}
  },
  tabs:{onUpdated:event(),onRemoved:event(),onReplaced:event()}, permissions:{onRemoved:event()}
};
vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../chrome/background.js'),'utf8'),
  {chrome,URL,crypto,clearTimeout,setTimeout});
function tab(tabId,url,flags={},documentLifecycle='active') {
  const p = pipe();
  p.name='media';
  p.sender={id,url,tab:{id:tabId,url,...flags},frameId:0,documentLifecycle};
  chrome.runtime.onConnect.fire(p);
  if (!p.done) p.onMessage.fire({type:'state',title:'Same',site:'forged',id:'forged',position:1,canPlay:true});
  return p;
}
for (const state of ['prerender','cached','pending_deletion'])
  assert(tab(1,'https://www.youtube.com/',{},state).done);
assert(tab(1,'https://www.youtube.com/',{discarded:true}).done);
assert(tab(1,'https://www.youtube.com/',{frozen:true}).done);
assert.equal(host.sent.length,0);
const a = tab(2,'https://vk.com/audio?private=1');
const b = tab(3,'https://www.youtube.com/watch?v=AbC12345678&private=2');
assert.equal(host.sent.length,2);
const [vk,yt] = host.sent;
assert.notEqual(vk.id,yt.id);
assert.equal(vk.site,'vk.com');
assert.equal(yt.youtube,'AbC12345678');
assert(!JSON.stringify(host.sent).includes('private'));
host.onMessage.fire({type:'command',id:vk.id,request:12,action:'seek',position:42});
assert.equal(a.sent[0].position,42);
assert.equal(b.sent.length,0);
a.onMessage.fire({type:'result',id:yt.id,request:12,ok:true});
assert.equal(host.sent.at(-1).id,vk.id);
// Old documents may still send library state until they are refreshed.
b.onMessage.fire({type:'state',title:'YouTube song',canPlay:true,likeKey:'old',liked:false});
assert(!('liked' in host.sent.at(-1)) && !('likeKey' in host.sent.at(-1)));
for (const action of ['like','unlike']) {
  host.onMessage.fire({type:'command',id:yt.id,request:13,action,likeKey:'old'});
  assert.equal(b.sent.length,0);
}
chrome.tabs.onUpdated.fire(3,{url:'https://www.youtube.com/watch?v=0123456789a'});
assert.equal(host.sent.at(-1).youtube,'0123456789a');
for (const why of ['discarded','frozen']) {
  const cold = tab(9,'https://www.youtube.com/watch?v=AbC12345678');
  chrome.tabs.onUpdated.fire(9,{[why]:true});
  assert(cold.done);
  cold.onMessage.fire({type:'state',title:'Late message',canPlay:true});
  assert.equal(host.sent.at(-1).type,'remove');
}
const old = tab(4,'https://vk.com/music');
const fresh = tab(4,'https://vk.com/audio');
assert(old.done && !fresh.done);
chrome.tabs.onReplaced.fire(8,4);
assert(fresh.done);
a.disconnect();
assert.equal(host.sent.at(-1).type,'remove');
assert(!host.done);
b.disconnect();
assert(host.done);
console.log("OK Chrome host origin, two tabs, command routing, SPA navigation, disconnect");
