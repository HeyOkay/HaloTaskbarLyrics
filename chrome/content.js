// ISOLATED world. A page may supply metadata for its own tab only.
// Never pass page-supplied objects, URLs, destinations or actions to the worker.
(() => {
  "use strict";
  if (window !== window.top || globalThis.__haloLyricsMediaV2) return;
  globalThis.__haloLyricsMediaV2 = true;
  const input = "HaloTaskbarLyrics:control:v2";
  const output = "HaloTaskbarLyrics:media:v2";
  const outstanding = new Map();
  let port, reconnect, active = !document.prerendering, state, delay = 500, flush, lastSent = -Infinity;
  let identity, likeKey, generation, watched, observer, waiting, recheck;

  function notify(message) {
    window.dispatchEvent(new CustomEvent(input, { detail: JSON.stringify(message) }));
  }

  function disconnect() {
    observer?.disconnect();
    clearTimeout(waiting?.timer);
    clearTimeout(recheck);
    watched = waiting = identity = likeKey = undefined;
    clearTimeout(reconnect);
    clearTimeout(flush);
    for (const timer of outstanding.values()) clearTimeout(timer);
    outstanding.clear();
    const old = port;
    port = null;
    old?.disconnect();
  }

  function lost(connection) {
    if (connection !== port) return;
    disconnect();
    if (!active || !state || !chrome.runtime?.id) return;
    // Ask again instead of replaying an old position after a worker restart.
    reconnect = setTimeout(() => notify({ type: "query" }), delay);
    delay = Math.min(delay * 2, 10000);
  }

  function post(message) {
    if (!port) return;
    try { port.postMessage(message); } catch { lost(port); }
  }

  function finish(request, ok) {
    if (!outstanding.has(request)) return;
    clearTimeout(outstanding.get(request));
    outstanding.delete(request);
    post({ type: "result", request, ok: ok === true });
  }

  function finishLike(ok) {
    if (!waiting) return;
    clearTimeout(waiting.timer);
    post({ type: "result", request: waiting.request, ok });
    waiting = undefined;
  }

  function checkLike() {
    if (!state || !globalThis.haloTrackLike) return;
    const control = haloTrackLike(state);
    const video = /(^|\.)youtube\.com$/.test(location.hostname) ? new URL(location.href).searchParams.get("v") : "";
    const track = JSON.stringify([state.title, state.artist, state.album, generation, video]);
    if (track !== identity) {
      identity = track;
      likeKey = crypto.randomUUID();
    }
    if (control?.button !== watched) {
      observer?.disconnect();
      watched = control?.button;
      if (watched) {
        observer ??= new MutationObserver(() => {
          clearTimeout(recheck);
          recheck = setTimeout(() => notify({ type: "query" }), 50);
        });
        observer.observe(watched.closest("ytmusic-like-button-renderer") || watched.parentElement || watched, {
          attributes:true, subtree:true, childList:true,
          attributeFilter:["aria-pressed","aria-checked","aria-label","title","like-status","class","href"]
        });
      }
    }
    if (control) {
      state.liked = control.liked;
      state.likeKey = likeKey;
    } else {
      delete state.liked;
      delete state.likeKey;
    }
    return control;
  }

  // Only a command received from our worker may modify a favourite. Ask the
  // current player again and require an exact match to the displayed track.
  function changeLike(message) {
    const { request, action } = message;
    const desired = action === "like";
    const current = port;
    notify({ type: "query" });
    const control = checkLike();
    if (current !== port || !active) return;
    if (waiting || !control || message.likeKey !== likeKey) {
      post({ type: "result", request, ok:false });
      return;
    }
    if (control.liked === desired) {
      post({ type: "result", request, ok:true });
      return;
    }
    waiting = { request, desired, key:likeKey, timer:setTimeout(() => finishLike(false), 2400) };
    try {
      control.button.click();
      // Replacement buttons can lose the observer along with the old node.
      notify({ type: "query" });
      setTimeout(() => { if (waiting?.request === request) notify({ type: "query" }); }, 700);
    } catch { finishLike(false); }
  }

  function connect() {
    if (!active || !state || port || !chrome.runtime?.id) return;
    clearTimeout(reconnect);
    try {
      const current = chrome.runtime.connect({ name: "media" });
      port = current;
      current.onDisconnect.addListener(() => {
        void chrome.runtime.lastError;
        lost(current);
      });
      current.onMessage.addListener(message => {
        if (port !== current) return;
        if (message?.type === "refresh") { notify({ type: "query" }); return; }
        if (message?.type !== "command") return;
        const { request, action, position } = message;
        if (!Number.isSafeInteger(request) || outstanding.has(request) || waiting?.request === request) return;
        if (action === "like" || action === "unlike") { changeLike(message); return; }
        if (!["play", "pause", "previous", "next", "seek"].includes(action)) return;
        outstanding.set(request, setTimeout(() => finish(request, false), 3000));
        notify({ type: "command", request, action, position });
      });
    } catch { lost(port); }
  }

  function publish() {
    flush = undefined;
    if (!state || !active) return;
    connect();
    checkLike();
    lastSent = performance.now();
    post(state);
    if (waiting) {
      if (state.likeKey && state.likeKey !== waiting.key) finishLike(false);
      else if (state.liked === waiting.desired) finishLike(true);
    }
  }

  const clean = s => typeof s === "string" ? s.replace(/[\x00-\x1f\x7f]/g, " ").trim().slice(0, 512) : "";
  const seconds = n => Number.isFinite(n) && n > 0 && n < 31536000 ? n : 0;
  window.addEventListener(output, e => {
    if (!active || typeof e.detail !== "string" || e.detail.length > 12000) return;
    let data;
    try { data = JSON.parse(e.detail); } catch { return; }
    if (data?.type === "result") {
      finish(data.request, data.ok);
      return;
    }
    if (data?.type === "empty") {
      state = null;
      disconnect();
      flush = undefined;
      return;
    }
    if (data?.type !== "state" || !clean(data.title)) return;
    generation = Number.isSafeInteger(data.generation) ? data.generation : 0;
    state = {
      type: "state", title: clean(data.title), artist: clean(data.artist), album: clean(data.album),
      playing: data.playing === true, video: data.video === true,
      position: seconds(data.position), duration: seconds(data.duration),
      rate: Number.isFinite(data.rate) && data.rate > 0 && data.rate <= 16 ? data.rate : 1,
      canPlay: data.canPlay === true, canSeek: data.canSeek === true,
      canPrevious: data.canPrevious === true, canNext: data.canNext === true
    };
    if (port) delay = 500;
    if (flush === undefined) flush = setTimeout(publish, Math.max(0, 150 - (performance.now() - lastSent)));
  });
  function suspend() {
    active = false;
    state = null;
    disconnect();
    flush = undefined;
  }
  function resume() {
    if (document.prerendering) return;
    active = true;
    notify({ type: "query" });
  }
  window.addEventListener("pagehide", suspend);
  window.addEventListener("pageshow", resume);
  document.addEventListener("freeze", suspend);
  document.addEventListener("resume", resume);
  document.addEventListener("prerenderingchange", resume);
  if (active) notify({ type: "query" });
})();
