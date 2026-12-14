'use strict';
const text = (en,ru) => chrome.i18n.getUILanguage().startsWith('ru') ? ru : en;
const statusLine = document.querySelector('#status'), hint = document.querySelector('#hint');
const allow = document.querySelector('#allow');
async function update() {
  const [tab] = await chrome.tabs.query({currentWindow:true,active:true});
  const {connected,count,like} = await chrome.runtime.sendMessage({type:'status',tab:tab?.id});
  const vk = /^https:\/\/(?:[\w-]+\.)*(?:vk\.com|vk\.ru|vkmusic\.ru)\//i.test(tab?.url);
  document.querySelector('#like').textContent = like == null ? '' : vk
    ? like ? text('My Music button available','Кнопка «Моя музыка» доступна')
      : text('My Music button not found in this player','У текущего плеера не найдена кнопка «Моя музыка»')
    : like ? text('Like button available','Кнопка «Нравится» доступна')
      : text('Like button not found in this player','У текущего плеера не найдена кнопка «Нравится»');
  statusLine.textContent = !count ? text('No media tabs yet','Пока нет вкладок с музыкой или видео')
    : connected ? text('Connected · Media tabs: ','Подключено · Вкладок с медиа: ') + count
    : text('Waiting for the desktop widget','Ожидание подключения к виджету');
}
update();
setInterval(update,1500);
(async () => {
  const [tab] = await chrome.tabs.query({currentWindow:true,active:true});
  if (!tab?.url?.startsWith('https://') || tab.incognito) return;
  const host = new URL(tab.url).hostname;
  const permission = {origins:['https://' + host + '/*']};
  const reload = text('If a track is missing, reload the tab and start playback.','Если трека нет в списке, обновите вкладку и запустите воспроизведение.');
  if (await chrome.permissions.contains(permission)) { hint.textContent = reload; return; }
  allow.hidden = false;
  allow.textContent = text('Enable on ','Подключить ') + host;
  allow.onclick = async () => {
    if (!await chrome.permissions.request(permission)) return;
    allow.hidden = true;
    await chrome.runtime.sendMessage({type:'enable',tab:tab.id});
    hint.textContent = reload;
  };
})();
