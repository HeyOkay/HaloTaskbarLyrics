// MAIN world. Only this script touches the page's media objects. It has no
// access to the extension port, tab identity or other tabs.
(() => {
  "use strict";
  if (window !== window.top) return;
  const installed = Symbol.for("HaloTaskbarLyrics.page.v2");
  if (window[installed]) return;
  window[installed] = true;

  const input = "HaloTaskbarLyrics:control:v2";
  const output = "HaloTaskbarLyrics:media:v2";
  const session = navigator.mediaSession;
  const actions = new Map();
  const observed = new WeakSet();
  const started = new WeakSet();
  const failed = new WeakSet();
  const detached = new Set();
  const recency = new WeakMap();
  const vk = /(^|\.)(vk\.com|vk\.ru|vkmusic\.ru)$/.test(location.hostname);
  const youtube = /(^|\.)youtube\.com$/.test(location.hostname);
  const events = ["play", "playing", "pause", "ended", "emptied", "loadstart", "error", "loadedmetadata",
    "durationchange", "seeked", "ratechange", "volumechange"];
  let serial = 0, pending, heartbeat, sent, positionState, playingSession;
  let generation = 0, lastMedia, lastSrc;
  const number = n => Number.isFinite(n) && n > 0 ? n : 0;
  const clean = s => typeof s === "string" ? s.trim().slice(0, 512) : "";

  function send(message) {
    window.dispatchEvent(new CustomEvent(output, { detail: JSON.stringify(message) }));
  }

  function schedule() {
    if (pending === undefined) pending = setTimeout(() => {
      pending = undefined;
      refresh(false);
    }, 60);
  }

  function changed(e) {
    if (!(e.target instanceof HTMLMediaElement)) return;
    if (e.type === "play" || e.type === "playing") recency.set(e.target, ++serial);
    if (e.type === "playing") {
      started.add(e.target);
      failed.delete(e.target);
    } else if (["emptied","loadstart","error","ended"].includes(e.type)) {
      started.delete(e.target);
      failed.delete(e.target);
      playingSession = null;
    }
    schedule();
  }
  for (const name of events) document.addEventListener(name, changed, true);

  // VK and other players can play new Audio() without ever inserting it
  // into the document. Observe calls without changing arguments, return
  // values (including the original promise) or synchronous exceptions.
  function watch(target, name, after) {
    if (typeof target?.[name] !== "function") return;
    try {
      target[name] = new Proxy(target[name], {
        apply(original, self, args) {
          const result = Reflect.apply(original, self, args);
          try { after(self, args); } catch { /* leave the site's call intact */ }
          return result;
        }
      });
    } catch { /* read-only API, DOM events still work */ }
  }
  watch(HTMLMediaElement.prototype, "play", media => {
    if (!observed.has(media)) {
      observed.add(media);
      detached.add(new WeakRef(media));
      for (const name of events) media.addEventListener(name, changed);
    }
    recency.set(media, ++serial);
    schedule();
  });
  watch(session, "setActionHandler", (self, [name, handler]) => {
    if (self !== session || !["play", "pause", "seekto", "previoustrack", "nexttrack"].includes(name)) return;
    if (handler) actions.set(name, handler);
    else actions.delete(name);
    schedule();
  });
  watch(session, "setPositionState", (self, [state]) => {
    if (self !== session) return;
    positionState = state?.duration > 0 ? {
      at: performance.now(), duration: state.duration, position: state.position || 0,
      rate: state.playbackRate || 1
    } : null;
    schedule();
  });

  function player() {
    const candidates = new Set(document.querySelectorAll("audio,video"));
    for (const ref of detached) {
      const m = ref.deref();
      if (m) candidates.add(m);
      else detached.delete(ref);
    }
    let best = null, score = -1;
    for (const m of candidates) {
      if (m.ended || m.error || m.srcObject || failed.has(m) || (!m.currentSrc && !m.src)) continue;
      // Restored YouTube tabs can already have a title, duration and a seek
      // offset. Only played ranges or actual playback are evidence of a player.
      if (!started.has(m) && !m.played.length) continue;
      const video = m instanceof HTMLVideoElement;
      const main = youtube && m.closest("#movie_player");
      if (video && !main && (m.muted || m.volume === 0) && !m.controls) continue;
      const rank = (!m.paused ? 32 : 0) + (!m.muted && m.volume > 0 ? 16 : 0) +
        (main || (vk && !video) ? 8 : 0) + (m.controls ? 4 : 0);
      if (rank > score || (rank === score && (recency.get(m) || 0) > (recency.get(best) || 0))) {
        best = m;
        score = rank;
      }
    }
    return best;
  }

  function snapshot(media) {
    const meta = session?.metadata;
    // Keep an action-only player on pause only after this document played it.
    // Cached metadata alone cannot resume a track.
    if (!media) {
      if (youtube || !meta?.title || !session.playbackState || session.playbackState === "none") {
        playingSession = null;
        return null;
      }
      if (session.playbackState === "playing") {
        if (!actions.has("pause")) return null;
        playingSession = meta;
      } else if (!actions.has("play") || playingSession !== meta) return null;
    }
    const title = clean(meta?.title) || clean(document.title).replace(/ - YouTube$/, "");
    if (!title) return null;
    const playing = media ? !media.paused : session.playbackState === "playing";
    const rate = number(media ? media.playbackRate : positionState?.rate) || 1;
    const duration = number(media ? media.duration : positionState?.duration);
    const elapsed = playing && positionState ? (performance.now() - positionState.at) * .001 * rate : 0;
    const position = number(media ? media.currentTime : (positionState?.position || 0) + elapsed);
    // Never pass a media URL across the bridge. Distinguish two consecutive
    // recordings with identical metadata by a document-local counter.
    const src = media?.currentSrc || media?.src || "";
    if (media !== (lastMedia?.deref() ?? null) || src !== lastSrc) {
      lastMedia = media ? new WeakRef(media) : undefined;
      lastSrc = src;
      generation++;
    }
    return {
      type: "state", title, artist: clean(meta?.artist), album: clean(meta?.album), playing, generation,
      position: duration ? Math.min(duration, position) : position, duration, rate,
      video: media ? media instanceof HTMLVideoElement : youtube,
      canPlay: !!media || actions.has(playing ? "pause" : "play"),
      canSeek: duration > 0 && (!!media || actions.has("seekto")),
      canNext: actions.has("nexttrack"), canPrevious: actions.has("previoustrack")
    };
  }

  function refresh(force) {
    clearTimeout(heartbeat);
    const state = snapshot(player());
    const signature = JSON.stringify(state);
    if (force || signature !== sent) {
      sent = signature;
      send(state || { type: "empty" });
    }
    if (state) heartbeat = setTimeout(() => refresh(state.playing), state.playing ? 2000 : 4000);
  }

  async function command({ action, request, position }) {
    let ok = false;
    const media = player();
    try {
      const state = snapshot(media);
      if (!state) return;
      if (action === "seek") {
        if (!state.canSeek || !Number.isFinite(position)) return;
        const seekTime = Math.max(0, Math.min(state.duration, position));
        if (media) media.currentTime = seekTime;
        else await actions.get("seekto")({ action: "seekto", seekTime, fastSeek: false });
      } else if (action === "play" || action === "pause") {
        if (!state.canPlay) return;
        if (state.playing !== (action === "play")) {
          if (media) await media[action]();
          else await actions.get(action)({ action });
        }
      } else if (action === "next" || action === "previous") {
        const name = action + "track";
        if (!actions.has(name)) return;
        await actions.get(name)({ action: name });
      } else return;
      ok = true;
    } catch {
      if (action === "play") {
        if (media?.paused) failed.add(media);
        playingSession = null;
      }
    }
    finally {
      send({ type: "result", request, ok });
      schedule();
    }
  }

  window.addEventListener(input, e => {
    if (typeof e.detail !== "string" || e.detail.length > 512) return;
    let message;
    try { message = JSON.parse(e.detail); } catch { return; }
    if (message?.type === "query") refresh(true);
    if (message?.type === "command" && Number.isSafeInteger(message.request)) void command(message);
  });
  window.addEventListener("pageshow", () => refresh(true));
  window.addEventListener("pagehide", () => { clearTimeout(heartbeat); clearTimeout(pending); pending = undefined; });
  document.addEventListener("visibilitychange", schedule);
  schedule();
})();
