// Uses the published demo as a person would, in headless Chrome: real clicks, real sound elements.
//   dotnet publish -c Release && node check.mjs [sim] [blocked] [notify] [pbx] [hidden] [recording] [agents]
// All but `sim`, `blocked` and `notify` make calls inside the PBX only: the echo test, and extensions 110 and 111.
import { find, open, pause, plays } from './browser.mjs';

const suites = {
  async sim(p) {
    await p.go('/'); await p.until('the app starts', `!!${'document.querySelector(".phone-launcher")'}`, 30);
    await p.picture('closed');
    await p.press('A customer calls');           // The first click also allows sound.
    await p.shows('an incoming call opens the phone', 'Incoming call');
    await p.playing('it rings'); await p.picture('incoming');
    await p.press('Answer'); await p.shows('it is answered', 'Connected'); await p.quiet('the ringing stops');
    await p.until('the app opens the page of the caller', `location.pathname === '/caller/%2B18135550100' && document.querySelector('h1').innerText === 'Example customer'`);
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
    // The app opens a caller's page on answer; the last call answered was 101's.
    await p.run(`Blazor.navigateTo('/caller/%2B18135550100')`);
    await p.until('the customer has the recording', `document.querySelectorAll('.recordings li').length === 1`);
    await plays(p); await p.picture('recordings');
    await p.go('/caller/8135550100'); await p.until('after a reload it is still there', `document.querySelectorAll('.recordings audio').length === 1`, 30); await p.press('Open the phone');
    await p.until('the phone stops moving', `!document.querySelector('.pondhawk-phone').innerText.includes('turn on the ringtone')`); // That line goes with the first click.
    await p.press('Sound settings'); await p.until('devices are listed', `document.querySelectorAll('.phone-devices select').length === 3`); await p.picture('devices');

    // The keys work from anywhere in the app.
    const key = letter => p.run(`document.querySelector('textarea, h1').dispatchEvent(new KeyboardEvent('keydown', { code: 'Key${letter}', key: '${letter}', altKey: true, shiftKey: true, bubbles: true }))`);
    await p.press('A customer calls'); await p.shows('a call rings', 'Incoming call');
    await key('A'); await p.shows('Alt+Shift+A answers it', 'Connected');
    await key('M'); await p.until('Alt+Shift+M mutes', `document.querySelector('.phone-call button[aria-pressed="true"]') !== null`);
    await key('H'); await p.shows('Alt+Shift+H holds', 'On hold');
    await key('H'); await p.until('and resumes', `!document.querySelector('.pondhawk-phone').innerText.includes('On hold')`);
    await key('X'); await p.shows('Alt+Shift+X hangs up', 'Call ended');

    // The app built its call history from the phone's events.
    await p.run(`Blazor.navigateTo('/calls')`);
    // In this demo it lasts as long as the page: the reload above started it again.
    await p.until('the app lists the call', `document.querySelectorAll('.calls tbody tr').length === 1`);
    await p.until('with how it ended and its quality', `document.querySelector('.calls tbody tr').innerText.includes('LocalHangUp') && document.querySelector('.calls tbody tr').innerText.includes('% lost')`);
    const events = ['CallStarted', 'CallAnswered', 'CallMuted', 'CallHeld', 'CallResumed', 'CallEnded', 'WrapUpStarted'];
    await p.until('and each event, in order', `[...document.querySelectorAll('.events li')].map(li => li.innerText.split(' ')[1]).filter(e => ${JSON.stringify(events)}.includes(e)).reverse().join() === '${events.join()}'`);
    await p.picture('calls');
  },

  // A call while the page is hidden shows a notification, and only then. The browser is given the permission the
  // agent would give, and the page is told it is hidden; the notifications themselves are Chrome's.
  async notify(p) {
    await p.go('/'); await p.until('the app starts', `!!document.querySelector('.phone-launcher')`, 30);
    await p.send('Browser.grantPermissions', { permissions: ['notifications'], origin: await p.run('location.origin') });
    await p.run(`(() => {
      window.notices = [];
      const Real = Notification;
      window.Notification = class extends Real {
        constructor(title, options) { super(title, options); notices.push({ title, body: options.body, notice: this }); }
        close() { this.closed = true; super.close(); }
      };
      Object.defineProperty(document, 'visibilityState', { get: () => 'hidden', configurable: true });
    })()`);
    await p.press('A customer calls'); await p.shows('a call rings', 'Incoming call');
    await p.until('a hidden page shows a notification', `notices.length === 1 && notices[0].title === 'Incoming call' && notices[0].body === '(813) 555-0100'`);
    await p.press('Answer'); await p.shows('it is answered', 'Connected');
    await p.until('answering takes the notification away', `notices[0].notice.closed === true`);
    await p.press('They hang up'); await p.press('Done');
    await p.run(`delete document.visibilityState`);
    await p.press('Extension 101 calls'); await p.shows('another call rings', 'Incoming call'); await pause(500);
    if (await p.run('notices.length') !== 1) throw new Error('a visible page showed a notification');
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
