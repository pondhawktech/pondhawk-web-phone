// Drives a page of the demo in headless Chrome: real clicks, real sound elements. Used by check.mjs here and in
// Pondhawk.Phone.Demo.Server.
import { spawn } from 'node:child_process';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { serve } from './serve.mjs';

export const find = text => `[...document.querySelectorAll('button')].find(b => !b.disabled && (b.innerText.trim() === ${JSON.stringify(text)} || b.ariaLabel === ${JSON.stringify(text)} || b.ariaLabel?.startsWith(${JSON.stringify(text + ':')})))`;
export const pause = ms => new Promise(r => setTimeout(r, ms));
const watch = `window.players = []; window.peers = [];
  window.Audio = class extends Audio { constructor(...a) { super(...a); players.push(this); } };
  window.RTCPeerConnection = class extends RTCPeerConnection { constructor(...a) { super(...a); peers.push(this); } };
  window.registers = 0; const send = WebSocket.prototype.send;
  window.sip = []; const stamp = () => (performance.now() / 1000).toFixed(2);
  const line = (way, data) => { if (typeof data === 'string' && /CSeq: \\d+ REGISTER/.test(data)) sip.push(stamp() + ' ' + way + ' ' + data.split('\\r\\n')[0] + ' ' + data.match(/CSeq: \\d+/)[0] + ' ' + data.match(/Call-ID: \\S+/)[0].slice(9, 17) + ' ' + ((data.match(/^(WWW-)?Authenticate:.*$/mi) ?? data.match(/^Authorization:.*$/mi) ?? [''])[0].replace(/response="[^"]*"/, 'response=…').slice(0, 200))); };
  WebSocket.prototype.send = function (data) { if (typeof data === 'string' && data.startsWith('REGISTER ')) registers++; line('>', data); return send.call(this, data); };
  const Socket = window.WebSocket; window.WebSocket = class extends Socket { constructor(...a) { super(...a); sip.push(stamp() + ' socket opened'); this.addEventListener('message', m => line('<', m.data)); this.addEventListener('close', () => sip.push(stamp() + ' socket closed')); } };
  window.signIns = 0; const get = window.fetch;
  window.fetch = function (input, init) { if (String(input?.url ?? input).endsWith('/phone/sign-in')) { signIns++; window.sip?.push((performance.now() / 1000).toFixed(2) + ' app: sign-in'); } else if (String(input?.url ?? input).includes('/phone/sign-in/')) window.sip?.push((performance.now() / 1000).toFixed(2) + ' app: ' + String(input?.url ?? input).split('/phone/')[1].replace(/[0-9a-f]{32}/, 'id')); return get.call(this, input, init); };`;

// A page of the demo in its own headless Chrome, with its own profile. Served by serve.mjs, or by the server at `base`.
export async function open(name, simulated, phone, base) {
  const server = base ? null : await serve(0, simulated, phone);
  const origin = base ?? `http://localhost:${server.address().port}`;
  const profile = await mkdtemp(join(tmpdir(), 'phone-demo-'));
  const chrome = spawn('google-chrome', ['--headless=new', '--no-first-run', '--remote-debugging-port=0', '--window-size=1100,900',
    `--user-data-dir=${profile}`, '--use-fake-device-for-media-stream', '--use-fake-ui-for-media-stream',
    '--autoplay-policy=document-user-activation-required', 'about:blank'], { stdio: 'ignore' });
  let port; for (let i = 0; !port && i < 100; i++) { await pause(100); port = await readFile(join(profile, 'DevToolsActivePort'), 'utf8').then(t => t.split('\n')[0], () => null); }
  const target = (await (await fetch(`http://127.0.0.1:${port}/json`)).json()).find(t => t.type === 'page');
  const socket = new WebSocket(target.webSocketDebuggerUrl); await new Promise(r => socket.onopen = r);
  const waiting = new Map(), errors = []; let id = 0;
  socket.onmessage = ({ data }) => {
    const m = JSON.parse(data);
    if (m.id) waiting.get(m.id)(m);
    if (m.method === 'Runtime.exceptionThrown') errors.push(m.params.exceptionDetails.exception?.description ?? m.params.exceptionDetails.text);
    if (m.method === 'Runtime.consoleAPICalled' && m.params.type === 'error') errors.push(m.params.args.map(a => a.value ?? a.description).join(' '));
  };
  const send = (method, params = {}) => new Promise(r => { waiting.set(++id, r); socket.send(JSON.stringify({ id, method, params })); });
  await send('Runtime.enable'); await send('Page.enable');
  await send('Page.addScriptToEvaluateOnNewDocument', { source: watch });

  const run = async expression => {
    const { result } = await send('Runtime.evaluate', { expression, awaitPromise: true, returnByValue: true });
    if (result.exceptionDetails) throw new Error(result.exceptionDetails.exception?.description);
    return result.result.value;
  };
  const until = async (what, expression, seconds = 15) => {
    for (const end = Date.now() + seconds * 1000; Date.now() < end; await pause(100)) if (await run(expression)) return console.log(`PASS  ${name}: ${what}`);
    throw new Error(`${what}. The phone shows: ${await run('document.querySelector(".pondhawk-phone")?.innerText')}`);
  };
  const at = async (x, y) => { for (const type of ['mousePressed', 'mouseReleased']) await send('Input.dispatchMouseEvent', { type, x, y, button: 'left', clickCount: 1 }); };
  const press = async text => {
    for (let i = 0; !await run(`!!${find(text)}`); i++) { if (i > 100) throw new Error(`No button "${text}"`); await pause(100); }
    const [x, y] = await run(`(() => { const b = ${find(text)}; b.scrollIntoView({ block: 'nearest' }); const r = b.getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height / 2]; })()`);
    await at(x, y);
  };
  return {
    run, until, press, at, errors, send,
    type: text => send('Input.insertText', { text }),
    shows: (what, text, seconds) => until(what, `document.querySelector('.pondhawk-phone')?.innerText.includes(${JSON.stringify(text)})`, seconds),
    playing: (what, seconds) => until(what, `players[0].loop && !players[0].paused && players[0].currentTime > 0`, seconds),
    quiet: what => until(what, `players[0].paused`),
    hide: () => fetch(`http://127.0.0.1:${port}/json/new?about:blank`, { method: 'PUT' }),
    go: path => send('Page.navigate', { url: `${origin}${path}` }),
    async picture(file) { if (process.env.PICTURES) await writeFile(join(process.env.PICTURES, `${name}-${file}.png`), Buffer.from((await send('Page.captureScreenshot')).result.data, 'base64')); },
    dark: on => send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: on ? 'dark' : 'light' }] }),
    async close() {
      socket.close(); chrome.kill(); await new Promise(r => chrome.once('exit', r)); server?.close(); server?.closeAllConnections();
      await rm(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }).catch(() => {});
    },
  };
}

export const plays = p => p.until('it plays', `(async () => { const a = document.querySelector('.recordings audio'); if (!a) return false; a.muted = true; await a.play(); await new Promise(r => setTimeout(r, 300)); return a.duration > 0 && a.currentTime > 0; })()`, 30);

