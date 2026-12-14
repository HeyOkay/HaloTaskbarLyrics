'use strict';
const host = 'com.heyokay.halotaskbarlyrics';
const defaults = chrome.runtime.getManifest().host_permissions;
const sources = new Map();
const scripts = [['MAIN',['page.js']],['ISOLATED',['likes.js','content.js']]];
const validKey = key => typeof key === 'string' && /^[a-zA-Z0-9_-]{1,100}$/.test(key);
let native = null, retry = 1000, timer = null, connected = false;

function send(message) {
  if (native) {
    try { native.postMessage(message); } catch { /* disconnected */ }
  }
}

function openHost() {
  if (timer || native || !sources.size) return;
  const port = chrome.runtime.connectNative(host);
  native = port;
  port.onDisconnect.addListener(() => {
    void chrome.runtime.lastError;
    if (native !== port) return;
    native = null;
    connected = false;
    if (!sources.size) return;
    timer = setTimeout(() => { timer = null; openHost(); }, retry);
    retry = Math.min(20000, retry * 2);
  });
  port.onMessage.addListener(msg => {
    if (native !== port) return;
    if (msg.type === 'ready') { connected = true; retry = 1000; return; }
    if (msg.type !== 'command' || !Number.isSafeInteger(msg.request) ||
        !['play','pause','next','previous','seek','like','unlike'].includes(msg.action)) return;
    const source = sources.get(msg.id);
    if (!source) return;
    const command = {type:'command', request:msg.request, action:msg.action, position:msg.position};
    if (msg.action === 'like' || msg.action === 'unlike') {
      if (!validKey(msg.likeKey) || msg.likeKey !== source.state.likeKey) {
        send({type:'result',id:source.id,request:msg.request,ok:false});
        return;
      }
      command.likeKey = msg.likeKey;
    }
    source.port.postMessage(command);
  });
  for (const source of sources.values()) publish(source);
}

function forget(source) {
  if (!sources.delete(source.id)) return;
  send({type:'remove', id:source.id});
  if (!sources.size) {
    clearTimeout(timer);
    timer = null;
    retry = 1000;
    connected = false;
    native?.disconnect();
    native = null;
  }
}

function retire(source) {
  source.retired = true;
  forget(source);
  source.port.disconnect();
}

function retireTab(tabId) {
  for (const source of sources.values()) if (source.tab === tabId) retire(source);
}

// Only the origin's hostname and a public YouTube video ID cross the bridge.
// Never relay arbitrary page messages, full URLs, HTML or artwork URLs.
function identify(source, url) {
  const u = new URL(url);
  source.site = u.hostname;
  const id = /(^|\.)youtube\.com$/.test(u.hostname)
    ? (u.searchParams.get('v') || u.pathname.match(/^\/(?:shorts|live|embed)\/([^/]+)/)?.[1]) : '';
  source.youtube = /^[\w-]{11}$/.test(id || '') ? id : '';
}

function publish(source) {
  send({type:'state', id:source.id, site:source.site, youtube:source.youtube, ...source.state});
}

function clean(s, length) {
  return typeof s === 'string' ? s.replace(/[\x00-\x1f\x7f]/g, ' ').trim().slice(0,length) : '';
}

chrome.runtime.onConnect.addListener(port => {
  const sender = port.sender;
  if (port.name !== 'media' || sender?.id !== chrome.runtime.id || sender.frameId !== 0 ||
      !sender.tab || sender.tab.incognito || sender.tab.discarded || sender.tab.frozen ||
      (sender.documentLifecycle && sender.documentLifecycle !== 'active') ||
      !sender.url?.startsWith('https://')) {
    port.disconnect();
    return;
  }
  const source = {id:crypto.randomUUID(), port, tab:sender.tab.id};
  identify(source, sender.tab.url || sender.url);
  port.onDisconnect.addListener(() => { source.retired = true; forget(source); });
  port.onMessage.addListener(m => {
    if (source.retired) return;
    if (m?.type === 'result' && Number.isSafeInteger(m.request) && sources.has(source.id)) {
      send({type:'result', id:source.id, request:m.request, ok:m.ok === true});
      return;
    }
    if (m?.type !== 'state') return;
    if (!m.playing && !m.canPlay) { forget(source); return; }
    const title = clean(m.title,512);
    if (!title) return;
    source.state = {
      title, artist:clean(m.artist,256), album:clean(m.album,256),
      playing:!!m.playing, video:!!m.video,
      duration:Number.isFinite(m.duration) ? m.duration : 0,
      position:Number.isFinite(m.position) ? m.position : 0,
      rate:Number.isFinite(m.rate) ? m.rate : 1,
      canPlay:!!m.canPlay, canSeek:!!m.canSeek, canNext:!!m.canNext, canPrevious:!!m.canPrevious
    };
    if (typeof m.liked === 'boolean' && validKey(m.likeKey)) {
      source.state.liked = m.liked;
      source.state.likeKey = m.likeKey;
    }
    if (!sources.has(source.id)) {
      sources.set(source.id,source);
      // Replaced documents can keep their old port until a navigation commits.
      for (const old of sources.values())
        if (old.tab === source.tab && old !== source) retire(old);
    }
    if (native) publish(source);
    else openHost();
  });
});

chrome.tabs.onUpdated.addListener((tabId, change) => {
  if (change.discarded || change.frozen) { retireTab(tabId); return; }
  if (!change.url?.startsWith('https://')) return;
  for (const source of sources.values()) {
    if (source.tab === tabId && new URL(change.url).hostname === source.site) {
      const previous = source.youtube;
      identify(source,change.url);
      if (previous !== source.youtube) {
        delete source.state.likeKey;
        delete source.state.liked;
        source.port.postMessage({type:'refresh'});
      }
      publish(source);
    }
  }
});
chrome.tabs.onRemoved.addListener(retireTab);
chrome.tabs.onReplaced.addListener((added, removed) => retireTab(removed));

async function inject(tabId) {
  for (const [world,files] of scripts) {
    await chrome.scripting.executeScript({target:{tabId},world,files});
  }
}

async function registerSites() {
  const {origins} = await chrome.permissions.getAll();
  const matches = origins.filter(o => !defaults.includes(o) && /^https:\/\/[a-z0-9.-]+\/\*$/.test(o));
  const registered = await chrome.scripting.getRegisteredContentScripts();
  for (const [world,files] of scripts) {
    const id = 'optional-' + world.toLowerCase();
    const found = registered.some(s => s.id === id);
    const entry = {id, world, js:files, matches, runAt:'document_start'};
    if (!matches.length) {
      if (found) await chrome.scripting.unregisterContentScripts({ids:[id]});
    } else if (found) await chrome.scripting.updateContentScripts([entry]);
    else await chrome.scripting.registerContentScripts([entry]);
  }
}

chrome.runtime.onInstalled.addListener(async () => {
  await registerSites();
  const {origins} = await chrome.permissions.getAll();
  if (origins.length) for (const tab of await chrome.tabs.query({url:origins})) {
    if (!tab.incognito && !tab.discarded && !tab.frozen) await inject(tab.id).catch(() => {});
  }
});
chrome.permissions.onRemoved.addListener(registerSites);
chrome.runtime.onMessage.addListener((msg, sender, reply) => {
  if (sender.url !== chrome.runtime.getURL('popup.html')) return;
  if (msg.type === 'status') {
    const current = [...sources.values()].find(s => s.tab === msg.tab);
    reply({connected, count:sources.size, like: current ? !!current.state.likeKey : null});
  } else if (msg.type === 'enable') {
    registerSites().then(() => inject(msg.tab)).then(() => reply(true), () => reply(false));
    return true;
  }
});
