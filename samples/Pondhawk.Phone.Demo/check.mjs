// Uses the published demo as a person would, in headless Chrome: real clicks, real sound elements.
//   dotnet publish -c Release && node check.mjs [sim] [blocked] [pbx] [hidden] [recording] [agents]
// All but `sim` and `blocked` make calls inside the PBX only: the echo test, and extensions 110 and 111.
import { spawn } from 'node:child_process';
import { mkdtemp, readFile, rm, writeFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { serve } from './serve.mjs';

const find = text => `[...document.querySelectorAll('button')].find(b => !b.disabled && (b.innerText.trim() === ${JSON.stringify(text)} || b.ariaLabel === ${JSON.stringify(text)}))`;
const pause = ms => new Promise(r => setTimeout(r, ms));
const watch = `window.players = []; window.peers = [];
  window.Audio = class extends Audio { constructor(...a) { super(...a); players.push(this); } };
  window.RTCPeerConnection = class extends RTCPeerConnection { constructor(...a) { super(...a); peers.push(this); } };`;

async function open(name, simulated, phone) {
  const server = await serve(0, simulated, phone);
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
    go: path => send('Page.navigate', { url: `http://localhost:${server.address().port}${path}` }),
    async picture(file) { if (process.env.PICTURES) await writeFile(join(process.env.PICTURES, `${name}-${file}.png`), Buffer.from((await send('Page.captureScreenshot')).result.data, 'base64')); },
    dark: on => send('Emulation.setEmulatedMedia', { features: [{ name: 'prefers-color-scheme', value: on ? 'dark' : 'light' }] }),
    async close() {
      socket.close(); chrome.kill(); await new Promise(r => chrome.once('exit', r)); server.close(); server.closeAllConnections();
      await rm(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }).catch(() => {});
    },
  };
}

const plays = p => p.until('it plays', `(async () => { const a = document.querySelector('.recordings audio'); if (!a) return false; a.muted = true; await a.play(); await new Promise(r => setTimeout(r, 300)); return a.duration > 0 && a.currentTime > 0; })()`, 30);

const suites = {
  async sim(p) {
    await p.go('/'); await p.until('the app starts', `!!${'document.querySelector(".phone-launcher")'}`, 30);
    await p.picture('closed');
    await p.press('A customer calls');           // The first click also allows sound.
    await p.shows('an incoming call opens the phone', 'Incoming call');
    await p.until('the app opens the page of the caller', `location.pathname === '/caller/%2B18135550100' && document.querySelector('h1').innerText === 'Example customer'`);
    await p.playing('it rings'); await p.picture('incoming');
    await p.press('Answer'); await p.shows('it is answered', 'Connected'); await p.quiet('the ringing stops');
    await p.press('Record'); await p.shows('the call is recorded', 'Pause recording'); await p.picture('recording');
    await p.press('Pause recording'); await p.shows('and paused', 'Recording paused');
    await p.press('Keypad'); await p.press('5'); await p.until('a key is sent', `document.querySelector('.phone-digits')?.innerText === '5'`); await p.press('Keypad');
    await p.press('Extension 101 calls'); await p.shows('a second call rings', 'Hold and answer'); await p.picture('second');
    await p.press('Hold and answer'); await p.shows('the first is held', 'On hold');
    await p.press('They hang up'); await p.shows('the second ends', 'Call ended');
    await p.press('Transfer'); await p.run(`document.querySelector('.phone-transfer input').focus()`); await p.type('101');
    await p.press('Talk to them first'); await p.shows('a transfer rings', 'Ringing. The first caller is on hold.', 20);
    await p.press('They answer'); await p.shows('they can talk', 'Connected. The first caller is on hold.'); await p.dark(true); await p.picture('transfer'); await p.dark(false);
    await p.press('Complete transfer'); await p.shows('the transfer completes', 'Transferred to 101.');
    const waits = `document.querySelector('.phone-wrap-up')`, status = `document.querySelector('.phone-status').innerText`;
    await p.until('wrap-up counts down', `/^0:[1-5]\\d$/.test(${waits}?.querySelector('time').innerText)`); await p.picture('wrap-up');
    await p.press('A customer calls'); await pause(700);
    if (await p.run(`document.querySelector('.phone-call:not(.ended)') !== null || !players[0].paused`)) throw new Error('a call rang during wrap-up');
    await p.press('More time'); await p.until('there is more time', `${waits}.querySelector('time').innerText.startsWith('1:')`);
    await p.press('Close the phone'); await p.shows('the closed phone shows wrap-up', 'Wrap-up'); await p.picture('wrap-up-closed'); await p.run(`document.querySelector('.phone-launcher').click()`);
    await p.press('Done'); await p.until('it ends', `!${waits} && ${status} === 'Ready'`);
    await p.press('Do not disturb'); await p.press('A customer calls'); await p.until('do not disturb refuses a call', `${status} === 'Do not disturb, 1 call refused'`); await p.picture('do-not-disturb');
    await p.press('Do not disturb'); await p.press('A customer calls'); await p.shows('the next call rings', 'Incoming call');
    await p.press('Decline'); await p.shows('declining starts no wrap-up', 'Declined'); if (await p.run(`!!${waits}`)) throw new Error('wrap-up started after a declined call');
    await p.until('the customer has the recording', `document.querySelectorAll('.recordings li').length === 1`);
    await plays(p); await p.picture('recordings');
    await p.go('/caller/8135550100'); await p.until('after a reload it is still there', `document.querySelectorAll('.recordings audio').length === 1`, 30); await p.press('Open the phone');
    await p.until('the phone stops moving', `!document.querySelector('.pondhawk-phone').innerText.includes('turn on the ringtone')`); // That line goes with the first click.
    await p.press('Sound settings'); await p.until('devices are listed', `document.querySelectorAll('.phone-devices select').length === 3`); await p.picture('devices');
  },

  async blocked(p) {
    await p.go('/notes'); await p.until('the app starts', `!!document.querySelector('.phone-launcher')`, 30);
    await p.run(`document.querySelector('.phone-launcher').click()`);       // A script's click does not count as the user's.
    await p.shows('the user is told that sound is off', 'turn on the ringtone');
    await p.run(`[...document.querySelectorAll('button')].find(b => b.innerText === 'A customer calls').click()`);
    await p.shows('a call comes in', 'Incoming call'); await p.picture('sound');
    await p.at(300, 30);
    await p.playing('one click anywhere starts the ringtone');
    await p.until('the message goes away', `!document.querySelector('.pondhawk-phone').innerText.includes('turn on the ringtone')`);
  },

  async pbx(p) {
    await p.go('/'); await p.until('the app starts', `!!document.querySelector('.phone-launcher')`, 30);
    await p.press('Open the phone'); await p.shows('the phone registers', 'Ready');
    await p.press('Sound settings');
    await p.until('the browser names the speakers', `document.querySelectorAll('.phone-devices select')[2].options.length > 2`);
    const ringer = await p.run(`(() => { const s = document.querySelectorAll('.phone-devices select')[2]; s.value = [...s.options].at(-1).value; s.dispatchEvent(new Event('change', { bubbles: true })); return s.value; })()`);
    await p.until('the ringtone speaker is saved', `JSON.parse(localStorage.getItem('pondhawk-phone-devices'))?.[2] === ${JSON.stringify(ringer)}`);
    await p.press('Sound settings');

    await p.press('*43'); await p.shows('a click on a number calls it', 'Connected');
    const heard = `(async () => [...(await peers.at(-1).getStats()).values()].find(s => s.type === 'inbound-rtp')?.packetsReceived ?? 0)()`;
    const before = await p.run(heard); await p.run(`document.querySelector('a[href=notes]').click()`);
    await p.until('the page changes', `location.pathname === '/notes'`);
    await p.until('the call goes on', `(async () => await ${heard} > ${before + 50})()`);
    await p.press('Hang up'); await p.shows('it ends', 'Call ended');

    await p.run(`document.querySelector('.phone-number input').focus()`); await p.type('110'); await p.press('Call');
    await p.until('a real incoming call rings on the chosen speaker', `players[0].loop && !players[0].paused && players[0].sinkId === ${JSON.stringify(ringer)} && location.pathname.startsWith('/caller/')`);
    await p.picture('incoming'); await p.press('Answer');
    await p.shows('two answered calls never share the microphone', 'On hold'); await p.quiet('the ringing stops'); await p.picture('self');
    await p.press('Hang up'); await p.until('both ends hang up', `document.querySelectorAll('.phone-call:not(.ended)').length === 0`);

    await p.go('/'); await p.until('after a reload the app starts', `!!document.querySelector('.phone-launcher')`, 30);
    await p.press('Open the phone'); await p.shows('it registers again', 'Ready'); await p.press('Sound settings');
    await p.until('the ringtone speaker is remembered', `document.querySelectorAll('.phone-devices select')[2]?.value === ${JSON.stringify(ringer)}`);
  },

  // Needs RECORDING_BUCKET and AWS_PROFILE. See serve.mjs.
  async recording(p) {
    await p.go('/'); await p.until('the app starts', `!!document.querySelector('.phone-launcher')`, 30);
    await p.press('Open the phone'); await p.shows('the phone registers', 'Ready');
    await p.run(`document.querySelector('.phone-number input').focus()`); await p.type('110'); await p.press('Call');
    await p.press('Answer'); await p.press('Record'); await p.shows('the PBX records', 'Pause recording');
    await pause(3000); await p.press('Hang up'); await p.until('the app keeps the recording', `document.querySelectorAll('.recordings li').length === 1`);
    await plays(p); await p.picture('player');
    console.log(`      ${await p.run(`document.querySelector('.recordings audio').duration.toFixed(1)`)} s from S3`);
  },

  // Two agents: 110, whose app records incoming calls by itself, and 111. Extension 111 is also the caller, on its first
  // line. Queue 600 offers its calls to 110 only. Needs the password of 111 in password-111, beside the one of 110.
  async agents(p) {
    const other = await open('agents, 111', false, { extension: '111' });
    const ready = async q => { await q.go('/'); await q.until('the app starts', `!!document.querySelector('.phone-launcher')`, 30); await q.press('Open the phone'); await q.shows('the phone registers', 'Ready'); };
    const dial = async (q, number) => { await q.run(`document.querySelector('.phone-number input').focus()`); await q.type(number); await q.press('Call'); };
    const active = `[...document.querySelectorAll('.phone-call:not(.held):not(.ended)')].at(-1)`;
    const onActive = text => other.run(`[...${active}.querySelectorAll('button')].find(b => b.innerText.trim() === '${text}').click()`);
    const says = (what, text) => other.until(what, `${active}?.querySelector('.phone-recording')?.innerText.includes('${text}')`);
    const over = q => q.until('every call is over', `document.querySelectorAll('.phone-call:not(.ended)').length === 0`, 20);
    const hangUp = async () => { for (let i = 0; i < 2; i++) if (await other.run(`!!${find('Hang up')}`)) { await other.press('Hang up'); await pause(700); } await over(other); await over(p); };
    const ids = q => q.run(`JSON.parse(localStorage.getItem('phone-demo-recordings') ?? '[]').map(r => r.Id)`);
    const same = async count => {
      const [first, second] = [await ids(p), await ids(other)];
      if (first.length !== count || first.join() !== second.join()) throw new Error(`the agents keep different ids: ${first} and ${second}`);
      console.log('PASS  agents: both agents keep the same id');
    };
    // The newest recording comes first. Its length shows what is in it: no pause, and the talk after a transfer.
    const lasts = async (least, most) => {
      await p.until('the newest recording is there', `document.querySelector('.recordings li')?.querySelector('audio')?.duration > 0`, 30); await plays(p);
      const seconds = await p.run(`document.querySelector('.recordings audio').duration`);
      console.log(`      ${seconds.toFixed(1)} s from S3`);
      if (seconds < least || seconds > most) throw new Error(`the recording should last ${least} to ${most} s`);
    };
    try {
      await Promise.all([ready(p), ready(other)]);
      await dial(other, '600'); await p.shows('a queue call rings', 'Incoming call', 40);
      await p.press('Answer'); await p.shows('it is recorded by itself', 'Pause recording'); await pause(2000);
      await p.press('Transfer'); await p.run(`document.querySelector('.phone-transfer input').focus()`); await p.type('111');
      await p.press('Talk to them first'); await other.press('Hold and answer'); await p.press('Complete transfer'); await over(p);
      await says('after an attended transfer the second agent sees the recording', 'Pause recording');
      await onActive('Pause recording'); await says('and pauses it', 'Recording paused'); await pause(3000);
      await onActive('Resume recording'); await says('and resumes it', 'Pause recording'); await pause(1500);
      await hangUp(); await same(1); await lasts(4, 7);

      if (await p.run(`!!${find('Done')}`)) await p.press('Done');
      await dial(other, '110'); await p.press('Answer'); await p.shows('a direct call is recorded too', 'Pause recording');
      await p.press('Transfer'); await p.run(`document.querySelector('.phone-transfer input').focus()`); await p.type('111'); await p.press('Transfer now');
      await other.press('Hold and answer'); await says('after a blind transfer it is still recorded', 'Pause recording'); await pause(4000);
      await hangUp(); await same(2); await lasts(4, 7);
      if (other.errors.length) throw new Error(`errors in the page of 111:\n${other.errors.join('\n')}`);
    } catch (e) { await other.picture('failed'); throw new Error(`${e.message}\n111 shows: ${await other.run('document.querySelector(".pondhawk-phone")?.innerText')}`); }
    finally { await other.close(); }
  },

  // A phone is mostly in a tab that nobody looks at. It must still ring at once. This covers Chrome's slowing to
  // one timer a second, not the later one to one a minute, which starts after 5 minutes.
  async hidden(p) {
    await p.go('/'); await p.until('the app starts', `!!document.querySelector('.phone-launcher')`, 30);
    await p.press('Open the phone'); await p.shows('the phone registers', 'Ready');
    await p.run(`document.querySelector('.phone-number input').focus()`); await p.type('110');
    await p.hide(); await p.until('the tab is hidden', `document.visibilityState === 'hidden'`);
    await pause(30000);
    const timer = await p.run(`new Promise(r => { const t = performance.now(); let n = 0; const next = () => ++n < 8 ? setTimeout(next, 1) : r(performance.now() - t); next(); })`);
    if (timer < 500) throw new Error(`Chrome did not slow the timers (${Math.round(timer)} ms), so this proves nothing`);
    const start = Date.now(); await p.run(`${find('Call')}.click()`);
    await p.shows('the incoming call arrives', 'Incoming call', 70); await p.playing('it rings');
    console.log(`      hidden: rang after ${Date.now() - start} ms; 8 short timers took ${Math.round(timer)} ms`);
    if (Date.now() - start > 5000) throw new Error('too late to be a phone');
    await p.run(`${find('Answer')}.click()`); await p.shows('it is answered', 'Connected');
    await p.run(`${find('Hang up')}.click()`); await p.until('it ends', `document.querySelectorAll('.phone-call:not(.ended)').length === 0`, 20);
  },
};

async function check(name) {
  const page = await open(name, !onPbx.includes(name), { recordIncoming: name === 'agents' });
  try { await suites[name](page); if (page.errors.length) throw new Error(`errors in the page:\n${page.errors.join('\n')}`); return true; }
  catch (e) { console.log(`FAIL  ${name}: ${e.message}`); await page.picture('failed'); return false; }
  finally { await page.close(); }
}

// Only one phone can hold the extension, so the checks on the PBX wait for each other. The others run beside them.
const onPbx = ['pbx', 'hidden', 'recording', 'agents'];
const chosen = process.argv.length > 2 ? process.argv.slice(2) : Object.keys(suites).filter(name => !['recording', 'agents'].includes(name) || process.env.RECORDING_BUCKET);
let pbx = Promise.resolve();
const results = await Promise.all(chosen.map(name => onPbx.includes(name) ? pbx = pbx.then(() => check(name)) : check(name)));
process.exit(results.every(Boolean) ? 0 : 1);
