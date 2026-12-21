// The browser half of the phone's user interface: sounds, saved devices, and the reload warning.
// The sounds are made here, so there are no audio files to license or to fail to load.
const RATE = 8000;
const SOUNDS = {
  ring: { seconds: 3, volume: 0.5, at: t => t < 1.2 ? trill(t) : 0 },
  ringback: { seconds: 6, volume: 0.2, at: t => t < 2 ? (tone(440, t) + tone(480, t)) / 2 : 0 },
  waiting: { seconds: 4, volume: 0.2, at: t => t < 0.3 ? tone(440, t) : 0 },
  silence: { seconds: 0.1, volume: 0, at: () => 0 },
};
const tone = (hertz, t) => Math.sin(2 * Math.PI * hertz * t);
const trill = t => tone(Math.floor(t * 20) % 2 ? 1000 : 800, t);
const KEY = 'pondhawk-phone-devices';

// One element for every sound: Safari unlocks elements one by one, not the page.
const player = new Audio();
const urls = {};
let turn = 0, owner = null, wanted = null; // wanted: the sound that should be playing now.

/** A sound as a WAV file. One loop of it holds the pause too, so no timer is needed in a background tab. */
export function wav(name) {
  const { seconds, volume, at } = SOUNDS[name], count = Math.round(seconds * RATE);
  const view = new DataView(new ArrayBuffer(44 + count * 2));
  const text = (offset, value) => [...value].forEach((c, i) => view.setUint8(offset + i, c.charCodeAt(0)));
  text(0, 'RIFF'); view.setUint32(4, 36 + count * 2, true); text(8, 'WAVEfmt ');
  view.setUint32(16, 16, true); view.setUint16(20, 1, true); view.setUint16(22, 1, true);
  view.setUint32(24, RATE, true); view.setUint32(28, RATE * 2, true); view.setUint16(32, 2, true); view.setUint16(34, 16, true);
  text(36, 'data'); view.setUint32(40, count * 2, true);
  for (let i = 0; i < count; i++) view.setInt16(44 + i * 2, at(i / RATE) * volume * 32767, true);
  return view.buffer;
}

const url = name => urls[name] ??= URL.createObjectURL(new Blob([wav(name)], { type: 'audio/wav' }));

async function sound(name, device, loop) {
  const mine = ++turn;
  player.pause();
  if (player.setSinkId && player.sinkId !== (device ?? '')) {
    // A missing speaker must not silence the phone, so it rings on the default one.
    await player.setSinkId(device ?? '').catch(() => player.setSinkId('').catch(() => {}));
    if (mine !== turn) return true;
  }
  player.src = url(name);
  player.loop = loop;
  try { await player.play(); return true; }
  catch (e) { return e.name !== 'NotAllowedError'; } // AbortError: a newer sound took over.
}

/** Plays a sound until it is replaced or stopped. False when the browser does not allow sound yet. */
export function play(name, device) {
  if (name === 'test') return sound('ring', device, false);
  wanted = [name, device];
  return sound(name, device, true);
}
export function stopSound() { wanted = null; turn++; player.pause(); }

// Browsers play nothing until the user has used the page. The first click or key turns sound on,
// and starts the ringtone if the phone is ringing at that moment.
async function unlock() {
  if (!await (wanted ? sound(...wanted, true) : sound('silence', null, false))) return;
  forget();
  owner?.invokeMethodAsync('SoundAllowed');
}
const forget = () => ['pointerdown', 'keydown'].forEach(e => document.removeEventListener(e, unlock, true));

/** Returns whether sound is allowed. If not, SoundAllowed is called on `page` once it is. */
export async function start(page) {
  owner = page;
  const allowed = await sound('silence', null, false);
  if (!allowed) ['pointerdown', 'keydown'].forEach(e => document.addEventListener(e, unlock, true));
  return allowed;
}
export function stop() { stopSound(); guard(false); forget(); shortcuts(null); stopNotifying(); owner = null; }

/** Asks before the page is closed or reloaded during a call, because that ends the call. */
const warn = e => e.preventDefault();
export const guard = on => (on ? addEventListener : removeEventListener)('beforeunload', warn);

export function loadDevices() {
  try { const saved = JSON.parse(localStorage.getItem(KEY)); return Array.isArray(saved) && saved.length === 3 ? saved : null; }
  catch { return null; }
}
export function saveDevices(...devices) {
  try { localStorage.setItem(KEY, JSON.stringify(devices)); } catch { /* Private window: chosen for this visit only. */ }
}

// ---- A call while the page is hidden ----

const notices = new Map();
let asking = null;

/** Browsers ask for permission only after a click: the agent's first one in the phone asks. */
export function allowNotifications() {
  if (!('Notification' in window) || Notification.permission !== 'default' || asking) return;
  asking = e => {
    if (!e.target?.closest?.('.pondhawk-phone')) return;
    stopAsking();
    Notification.requestPermission().catch(() => {});
  };
  ['pointerdown', 'keydown'].forEach(e => document.addEventListener(e, asking, true));
}
function stopAsking() {
  if (asking) ['pointerdown', 'keydown'].forEach(e => document.removeEventListener(e, asking, true));
  asking = null;
}

/** Shows a notification for a ringing call, only while the page is hidden. Clicking it brings the page forward. */
export function notifyCall(id, title, body) {
  if (document.visibilityState === 'visible' || !('Notification' in window) || Notification.permission !== 'granted') return false;
  const notice = new Notification(title, { body, tag: `pondhawk-phone-${id}`, requireInteraction: true });
  notice.onclick = () => { window.focus(); notice.close(); };
  notices.set(id, notice);
  return true;
}
export function clearNotification(id) { notices.get(id)?.close(); notices.delete(id); }
function stopNotifying() { stopAsking(); notices.forEach(n => n.close()); notices.clear(); }

// ---- Keys ----

let keys = null;

/** Parses "Alt+Shift+A" into what a key event says; letters and digits by their place, not by what Alt types. */
export function parseShortcut(text) {
  const parts = text.split('+').map(p => p.trim()).filter(Boolean);
  const key = parts.pop() ?? '';
  const has = name => parts.some(p => p.toLowerCase() === name);
  const code = /^[a-z]$/i.test(key) ? `Key${key.toUpperCase()}` : /^[0-9]$/.test(key) ? `Digit${key}` : key;
  return { code, alt: has('alt'), shift: has('shift'), ctrl: has('control') || has('ctrl'), meta: has('meta') };
}
const matches = (s, e) => (e.code === s.code || e.key === s.code)
  && e.altKey === s.alt && e.shiftKey === s.shift && e.ctrlKey === s.ctrl && e.metaKey === s.meta;

/** Listens for the phone's keys anywhere on the page, and tells the phone which action was asked for. */
export function shortcuts(map) {
  if (keys) document.removeEventListener('keydown', keys, true);
  keys = null;
  if (!map) return;
  const wanted = Object.entries(map).filter(([, text]) => text).map(([action, text]) => [action, parseShortcut(text)]);
  keys = e => {
    const found = wanted.find(([, s]) => matches(s, e));
    if (!found || e.repeat) return;
    e.preventDefault();
    owner?.invokeMethodAsync('Shortcut', found[0]);
  };
  document.addEventListener('keydown', keys, true);
}

