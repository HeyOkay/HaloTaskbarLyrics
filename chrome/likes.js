// Isolated world only. Discover the native control in the actual player,
// never comments, recommendations, a search result or another playlist row.
// Nothing from a page-supplied event is an instruction to click a button.
(() => {
  "use strict";
  if (globalThis.haloTrackLike || window !== window.top) return;
  const host = location.hostname;
  const vk = /(^|\.)(vk\.com|vk\.ru|vkmusic\.ru)$/.test(host);
  const yandex = /^music\.yandex\.(ru|com|kz|by|uz)$/.test(host);
  const ytMusic = host === "music.youtube.com";
  const youtube = /^(www\.|m\.)?youtube\.com$/.test(host);
  if (!vk && !yandex && !ytMusic && !youtube) return;

  const normalize = s => (s || "").normalize("NFKC").replace(/[‐‑‒–—―−]/g, "-")
    .replace(/[\u200b-\u200f]/g, "").replace(/\s+/g, " ").trim().toLowerCase();
  const matches = (node, title) => !!node && !!title && [node.textContent, node.getAttribute("title")]
    .some(s => normalize(s) === normalize(title));
  const usable = el => el && !el.disabled && !el.closest('[hidden],[inert],[aria-disabled="true"]') &&
    el.isConnected && typeof el.click === "function";
  function buttonState(button, renderer = null) {
    if (!usable(button)) return;
    const pressed = button.getAttribute("aria-pressed") ?? button.getAttribute("aria-checked");
    if (pressed === "true" || pressed === "false") return { button, liked: pressed === "true" };
    const status = renderer?.getAttribute("like-status");
    if (["LIKE","DISLIKE","INDIFFERENT"].includes(status)) return { button, liked: status === "LIKE" };
  }

  function youtubeControl(state) {
    const player = document.querySelector("#movie_player");
    if (!player || player.matches(".ad-showing,.ad-interrupting")) return;
    if (ytMusic) {
      const bar = document.querySelector("ytmusic-player-bar");
      if (!matches(bar?.querySelector(".title"), state.title)) return;
      const renderer = bar.querySelector("ytmusic-like-button-renderer");
      const button = renderer?.querySelector("#like-button-renderer button,#like-button button,#button-shape-like button") ||
        renderer?.querySelector("#like-button,#like-button-renderer,.like");
      return buttonState(button, renderer);
    }
    const url = new URL(location.href);
    const id = url.searchParams.get("v") || url.pathname.match(/^\/live\/([\w-]{11})/)?.[1];
    if (!/^[\w-]{11}$/.test(id || "")) return;
    const watch = player.closest("ytd-watch-flexy");
    if (!watch || watch.getAttribute("video-id") !== id) return;
    const metadata = watch.querySelector("ytd-watch-metadata");
    if (!matches(metadata?.querySelector("h1"), state.title)) return;
    const button = metadata.querySelector("#actions like-button-view-model button[aria-pressed]," +
      "#actions #segmented-like-button button[aria-pressed],#actions #like-button button[aria-pressed]");
    return buttonState(button);
  }

  // With some music services the accessible name describes the next action.
  // Never confuse dislike, add-to-playlist or delete-from-library with a like.
  function heart(button) {
    if (!usable(button)) return;
    const test = button.getAttribute("data-testid") || button.getAttribute("data-test-id") || "";
    const label = normalize(button.getAttribute("aria-label") || button.getAttribute("title") ||
      button.getAttribute("data-tooltip-text"));
    if (/dislike/i.test(test) || /^(dislike|не нравится)/.test(label)) return;
    const remove = /^(убрать (отметку |из )(«?нравится»?|избранного)|убрать лайк|больше не нравится|мне больше не нравится|unlike|remove (from (liked songs|favorites|favourites)|like))$/.test(label);
    const add = /^(мне нравится|нравится|поставить лайк|добавить в (избранное|«?мне нравится»?)|like|add to (liked songs|favorites|favourites))$/.test(label);
    const icon = button.querySelector('svg[class*="Icon--like"],use[href*="like"],use[href*="heart"]');
    if (!remove && !add && !icon && !/like|heart|favorite/i.test(test)) return;
    const shape = icon?.getAttribute("href") || icon?.getAttribute("class") || "";
    if (/dislike/i.test(shape)) return;
    const pressed = buttonState(button);
    if (pressed) return pressed;
    if (remove) return { button, liked: true };
    if (/like(?:_outline)?_\d+/.test(shape)) return { button, liked: !shape.includes("outline") };
    if (add) return { button, liked: false };
  }

  // VK's player uses a plus/check for the current track's membership in
  // My Music. A plus on a playlist or in a search result is unrelated.
  function vkLibrary(button) {
    if (!usable(button)) return;
    const text = normalize(button.getAttribute("aria-label") || button.getAttribute("title") ||
      button.getAttribute("data-tooltip-text") || button.getAttribute("data-original-title"));
    const kind = button.getAttribute("data-testid") || button.getAttribute("class") || "";
    if (/playlist|плейлист|queue|очеред|подпис|follow|share|поделит|dislike|album|альбом/i.test(text + " " + kind)) return;
    const add = /^(добавить( (трек|аудиозапись|песню))? (в (мою |свою )?(музыку|аудиозаписи)|к себе)|add (track |song )?to (my |your )?(music|audio|library))$/.test(text);
    const remove = /^((удалить|убрать)( (трек|аудиозапись|песню))? из (моей |своей )?(музыки|аудиозаписей)|remove (track |song )?from (my |your )?(music|audio|library))$/.test(text);
    if (add || remove) return {button, liked:remove};
    const svg = button.querySelector('svg[class*="Icon--"],use[href],use[xlink\\:href]');
    const icon = svg?.getAttribute("class") || svg?.getAttribute("href") || svg?.getAttribute("xlink:href") || "";
    if (/playlist|queue|album/i.test(icon)) return;
    const isAdd = /(?:^|[-_#])(?:add|plus|check|done)(?:_outline)?(?:_\d+|\s|$)/i.test(icon);
    if (!isAdd && !/player.*(?:add|library|my_audio)|audio_page_player_add/i.test(kind)) return;
    const pressed = buttonState(button);
    if (pressed) return pressed;
    if (/^(удалить|убрать|remove|delete)$/.test(text) || /(?:^|[-_#])(?:check|done)(?:_outline)?(?:_\d+|\s|$)/i.test(icon))
      return {button, liked:true};
    if (/^(добавить|add)$/.test(text) || /(?:^|[-_#])(?:add|plus)(?:_outline)?(?:_\d+|\s|$)/i.test(icon))
      return {button, liked:false};
  }

  // VK's full player uses generated CSS classes and unlabeled buttons.
  // Anchor on its transport icons. The top navigation player has no library
  // action and playlist rows have independent, smaller add buttons.
  function vkPlayerBar(state) {
    const bars = document.querySelectorAll("section button svg.vkuiIcon--skip_back_24");
    let result, found = false;
    for (const back of bars) {
      const bar = back.closest("section");
      if (!bar || !bar.querySelector("button svg.vkuiIcon--skip_forward_24") ||
          !bar.querySelector("button svg.vkuiIcon--play_circle_28,button svg.vkuiIcon--pause_circle_28") ||
          bar.querySelector('[class*="AudioCellCompositeRowsLayout"],.audio_row,[role="listitem"]')) continue;
      const buttons = bar.querySelectorAll("button");
      if (buttons.length > 32) continue;
      found = true;
      const labels = [...bar.querySelectorAll("a,span,div")].filter(n => n.childElementCount < 10);
      if (!labels.some(n => matches(n, state.title)) ||
          (state.artist && !labels.some(n => matches(n, state.artist)))) continue;
      const actions = [...buttons].filter(b => b.querySelector(
        "svg.vkuiIcon--add_24,svg.vkuiIcon--done_24,svg.vkuiIcon--done_outline_24," +
        "svg.vkuiIcon--check_24,svg.vkuiIcon--check_outline_24"));
      if (actions.length !== 1 || result) return null;
      result = vkLibrary(actions[0]);
      if (!result) return null;
    }
    return found ? result ?? null : undefined;
  }

  function musicControl(state) {
    if (state.video) return;
    if (vk) {
      const bar = vkPlayerBar(state);
      if (bar !== undefined) return bar;
    }
    const titles = document.querySelectorAll(vk
      ? '[data-testid*="player" i][data-testid*="title" i],[class*="player" i][class*="title" i],' +
        '[data-testid*="player" i] [data-testid*="title" i],[class*="AudioPlayer"] [class*="title" i],' +
        '.audio_page_player_title_song,.audio_page_player_title_song_title,.top_audio_player_title'
      : '[data-test-id="PLAYERBAR_DESKTOP"] [data-test-id="TRACK_TITLE"],[class*="PlayerBar"] [class*="Meta_title"],.player-controls__track .d-track__title');
    for (const title of titles) {
      if (!matches(title, state.title)) continue;
      let root = title.parentElement;
      for (let depth = 0; root && depth < 8 && root !== document.body; ++depth, root = root.parentElement) {
        if (root.matches("main,header,nav,section,[role=main],#page_layout,#page_body,#root,#__next")) break;
        // Never climb from a compact bar to a list or the surrounding page.
        if (root.querySelector('[data-testid="AudioRow"],.audio_row,[data-test-id="TRACK_PLAYLIST"]')) break;
        const buttons = root.querySelectorAll('button,[role="button"],.player-controls__btn_like,.audio_page_player_add');
        if (buttons.length > 32) break;
        const hits = Array.from(buttons, vk ? vkLibrary : heart).filter(Boolean);
        if (hits.length === 1) return hits[0];
        if (hits.length > 1) break;
      }
    }
  }

  globalThis.haloTrackLike = state => {
    try {
      return (youtube || ytMusic ? youtubeControl(state) : musicControl(state)) ?? null;
    } catch { return null; } // Site markup can change during SPA navigation.
  };
})();
