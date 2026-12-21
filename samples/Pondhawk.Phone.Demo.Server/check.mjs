// The live tests of pondhawk-pbx issue 16: extensions the app's server makes, on the PBX's test range 900–919.
//   dotnet publish ../Pondhawk.Phone.Demo -c Release && dotnet publish -c Release && node check.mjs
// Needs the VPN, AWS_PROFILE (a login that may assume pondhawk-pbx-provisioning-test), RECORDING_BUCKET, and the
// passwords of 110 and 111, as the demo's check.mjs. Takes about 5 minutes: the PBX needs about 4 s per change, and
// one step waits past the phone's minute check. Each step is logged with its UTC time, for the PBX's logs.
import { execFile, spawn } from 'node:child_process';
import { find, open, pause } from '../Pondhawk.Phone.Demo/browser.mjs';

const aws = (...args) => new Promise((resolve, reject) =>
  execFile('aws', args, (error, out, problem) => error ? reject(new Error(problem.trim() || error.message)) : resolve(out.trim())));
const now = () => new Date().toISOString().slice(11, 19) + 'Z';
const log = text => console.log(`${now()}  ${text}`);
const need = (ok, text) => { if (!ok) throw new Error(text); log(`PASS  ${text}`); };

// The server, with the test role's credentials, which never leave this process.
const account = await aws('sts', 'get-caller-identity', '--query', 'Account', '--output', 'text');
const [key, secret, token] = (await aws('sts', 'assume-role', '--role-arn', `arn:aws:iam::${account}:role/pondhawk-pbx-provisioning-test`,
  '--role-session-name', 'web-phone-check', '--query', 'Credentials.[AccessKeyId,SecretAccessKey,SessionToken]', '--output', 'text')).split(/\s+/);
const port = 5300 + Math.floor(Math.random() * 600);
const { AWS_PROFILE, ...rest } = process.env;
const server = spawn('dotnet', ['bin/Release/net10.0/publish/Pondhawk.Phone.Demo.Server.dll'], {
  cwd: import.meta.dirname, stdio: ['ignore', 'inherit', 'inherit'],
  env: { ...rest, AWS_ACCESS_KEY_ID: key, AWS_SECRET_ACCESS_KEY: secret, AWS_SESSION_TOKEN: token, Port: String(port) },
});
const base = `http://localhost:${port}`;
for (let i = 0; i < 100 && !(await fetch(`${base}/demo-server.json`).then(r => r.ok, () => false)); i++) await pause(200);

const api = async (method, path) => {
  const started = Date.now(), response = await fetch(base + path, { method, headers: { 'X-Pondhawk-Phone': '1' } });
  const body = await response.text();
  log(`      ${method} ${path}: ${response.status} ${body} in ${((Date.now() - started) / 1000).toFixed(1)} s`);
  return { status: response.status, body: body ? JSON.parse(body) : null };
};

const pages = [];
const close = async p => { pages.splice(pages.indexOf(p), 1); await p.close(); };
const launcher = `!!document.querySelector('.phone-launcher')`;
const agent = async (label, user) => {
  const p = await open(label, false, null, base); pages.push(p);
  await p.go(`/demo/sign-in-as/${user}`); await p.until('the app starts', launcher, 30); await p.press('Open the phone');
  return p;
};
const desk = async extension => {
  const p = await open(extension, false, { extension }); pages.push(p);
  await p.go('/'); await p.until('the app starts', launcher, 30); await p.press('Open the phone'); await p.shows('it registers', 'Ready');
  return p;
};
const dial = async (p, number) => { await p.run(`document.querySelector('.phone-number input').focus()`); await p.type(number); await p.press('Call'); };
const stats = p => p.run(`(async () => { const s = [...(await peers.at(-1).getStats()).values()];
  return [s.find(x => x.type === 'inbound-rtp')?.packetsReceived ?? 0, s.find(x => x.type === 'outbound-rtp')?.packetsSent ?? 0]; })()`);
const audio = async (p, what) => {
  const before = await stats(p); await pause(2000); const after = await stats(p);
  need(after[0] - before[0] > 70 && after[1] - before[1] > 70, `${what}: ${after[0] - before[0]} packets in, ${after[1] - before[1]} out in 2 s`);
};
// The longest time without a packet in, measured in the page every 20 ms.
const watchGaps = p => p.run(`(() => { window.gap = { last: 0, at: performance.now(), longest: 0 };
  window.gapTimer = setInterval(async () => { const s = [...(await peers.at(-1).getStats()).values()].find(x => x.type === 'inbound-rtp');
    const t = performance.now(); if ((s?.packetsReceived ?? 0) > gap.last) { gap.last = s.packetsReceived; gap.at = t; } else gap.longest = Math.max(gap.longest, t - gap.at); }, 20); })()`);
const longestGap = p => p.run(`(() => { clearInterval(gapTimer); return Math.round(gap.longest); })()`);
const over = p => p.until('every call is over', `document.querySelectorAll('.phone-call:not(.ended)').length === 0`, 20);
const recordingIds = p => p.run(`JSON.parse(localStorage.getItem('phone-demo-recordings') ?? '[]').map(r => r.Id)`);
const wake = p => p.run(`document.dispatchEvent(new Event('visibilitychange'))`); // What the phone does when the page is shown again.
const inS3 = async (id, seconds = 60) => {
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await pause(2000)) {
    const listed = await aws('s3api', 'list-objects-v2', '--bucket', process.env.RECORDING_BUCKET, '--prefix', `recordings/${new Date().toISOString().slice(0, 10).replaceAll('-', '/')}/${id}`, '--query', 'Contents[].[Key,Size]', '--output', 'text');
    const [, size] = listed.split(/\s+/);
    if (listed && listed !== 'None') return (Number(size) - 44) / 16000;
  }
  return null;
};

let failed = false;
try {
  // ---- Test 1: a provisioned extension works ----
  log('== Test 1');
  const ann = await api('POST', '/demo/agents/ann');
  need(ann.status === 200 && ann.body.extension === '900', 'an extension is created without a number: 900');
  const a = await agent('900 first', 'ann');
  await a.shows('it registers', 'Ready', 20);
  need(await a.run('registers') <= 2, `900 registered on the first try (${await a.run('registers')} REGISTER messages, with the challenge)`);
  const p110 = await desk('110');
  await dial(a, '110'); await p110.shows('110 rings', 'Incoming call', 20); await p110.press('Answer'); await a.shows('900 to 110 connects', 'Connected');
  await audio(a, '900 calling 110, at 900'); await audio(p110, '900 calling 110, at 110');
  await a.press('Hang up'); await over(a); await over(p110);
  await dial(p110, '900'); await a.shows('900 rings', 'Incoming call', 20); await a.press('Answer'); await p110.shows('110 to 900 connects', 'Connected');
  await audio(a, '110 calling 900, at 900'); await audio(p110, '110 calling 900, at 110');
  await a.press('Record'); await a.shows('recording on', 'Pause recording'); log('      recording on');
  await pause(1500); await a.press('Pause recording'); await a.shows('recording paused', 'Recording paused'); log('      recording paused');
  await pause(1500); await a.press('Resume recording'); await a.shows('recording on again', 'Pause recording'); log('      recording on again');
  await pause(1500); await p110.press('Hang up'); await over(a); await over(p110);

  // The browser measured the call, and the app's listener kept it.
  await a.run(`Blazor.navigateTo('/calls')`);
  await a.until('the app\'s call history has the call with its measured quality', `/RemoteHangUp.*% lost.*ms round trip/s.test(document.querySelector('.calls tbody tr')?.innerText ?? '')`, 10);
  log(`      quality: ${await a.run(`document.querySelector('.calls tbody tr td:last-child').innerText`)}`);

  // What a second tab of the same browser does before the tab lock refuses it: it gets a login, and never registers.
  await a.run(`fetch('/phone/sign-in', { method: 'POST', headers: { 'X-Pondhawk-Phone': '1' } }).then(r => r.status)`);
  await wake(a); await pause(3000);
  need(await a.run(`document.querySelector('.pondhawk-phone').innerText.includes('Ready')`),
    'a login fetched by a second tab that never registers does not stop the phone in use');

  const b = await agent('900 second', 'ann');
  await b.shows('a second computer signs in as the same agent', 'Ready', 20);
  await wake(a); await a.shows('the first one stops', 'In use on another computer', 20);
  await dial(p110, '900'); await b.shows('the second one gets the call', 'Incoming call', 20);
  need(!(await a.run(`document.querySelector('.pondhawk-phone').innerText.includes('Incoming call')`)), 'the first one does not ring');
  await b.press('Answer'); await p110.shows('it connects', 'Connected'); await p110.press('Hang up'); await over(b); await over(p110);
  await close(a);

  // ---- Test 2: a change doesn't disturb a call ----
  log('== Test 2');
  const p111 = await desk('111');
  await dial(p111, '110'); await p110.shows('110 rings', 'Incoming call', 20); await p110.press('Answer'); await p111.shows('111 to 110 connects', 'Connected');
  await p110.press('Record'); await p110.shows('recording on', 'Pause recording');
  const answered = Date.now(); await watchGaps(p110); await watchGaps(p111);
  const bob = await api('POST', '/demo/agents/bob');
  need(bob.status === 200 && bob.body.extension === '901', 'an extension is created during the call: 901');
  await pause(Math.max(0, answered + 10000 - Date.now()));
  const gaps = [await longestGap(p110), await longestGap(p111)];
  need(gaps.every(g => g < 300), `no gap in the audio: the longest without a packet was ${gaps[0]} ms at 110, ${gaps[1]} ms at 111`);
  need(await p110.run(`document.querySelector('.pondhawk-phone').innerText.includes('Connected')`), 'the call is still up');
  const talked = (Date.now() - answered) / 1000;
  await p111.press('Hang up'); await over(p110); await over(p111);
  const [call2] = (await recordingIds(p110)).slice(-1);
  const length2 = await inS3(call2);
  need(length2 !== null && length2 > talked - 3, `the recording uploads, ${length2?.toFixed(1)} s for about ${talked.toFixed(0)} s recorded`);

  // ---- Test 3: deleting an extension ends its call ----
  log('== Test 3');
  await dial(b, '110'); await p110.shows('110 rings', 'Incoming call', 20); await p110.press('Answer'); await b.shows('900 to 110 connects', 'Connected');
  await b.press('Record'); await b.shows('recording on', 'Pause recording'); await pause(3000);
  const removed = await api('DELETE', '/demo/agents/ann');
  need(removed.status === 204, 'the agent and extension 900 are deleted');
  await over(b); await over(p110); log('PASS  the call ended on both phones');
  const [call3] = (await recordingIds(b)).slice(-1);
  const length3 = await inS3(call3);
  need(length3 !== null && length3 > 2, `the recording up to then uploads: ${length3?.toFixed(1)} s, id ${call3}`);
  const [registers, signIns] = [await b.run('registers'), await b.run('signIns')];
  await wake(b);
  await b.until('the open phone is refused and stops', `!document.querySelector('.pondhawk-phone').innerText.includes('Ready')`, 30);
  log(`      the phone shows: ${(await b.run(`document.querySelector('.phone-status')?.innerText`))}`);
  await pause(2000);
  need(await b.run('signIns') === signIns + 1, 'it asked the app for its login once more, and the app has none');
  const refused = await b.run('registers');
  log('      waiting 70 s, past the minute check'); await pause(70000);
  need(refused - registers === 2, `its one attempt was one REGISTER and one answer to the challenge (${refused - registers} sent)`);
  need(await b.run('registers') === refused, 'it never tried again');
  const again = await api('DELETE', '/demo/extensions/900');
  need(again.status === 404, 'deleting 900 again answers 404, which the app treats as done');
  await close(b);

  // ---- Test 4: password change ----
  log('== Test 4');
  const c = await agent('901', 'bob');
  await c.shows('901 registers', 'Ready', 20);
  // During a call: the refusal must not end it.
  await dial(c, '110'); await p110.shows('110 rings', 'Incoming call', 20); await p110.press('Answer'); await c.shows('901 to 110 connects', 'Connected');
  const [registers4, signIns4] = [await c.run('registers'), await c.run('signIns')];
  const changed = await api('PUT', '/demo/agents/bob/password');
  need(changed.status === 204, 'the password of 901 is changed during its call');
  await wake(c);
  await c.until('the old password is refused', `signIns > ${signIns4}`, 30);
  await c.until('and the new one registers', `registers >= ${registers4 + 4} && document.querySelector('.phone-status').innerText === 'Ready'`, 30);
  if (await c.run('signIns') !== signIns4 + 1) console.log((await c.run('sip')).slice(-30).join('\n'));
  need(await c.run('signIns') === signIns4 + 1, `one more login was asked for (${await c.run('signIns') - signIns4})`);
  need(await c.run('registers') - registers4 === 4, `two REGISTER messages refused, two with the new password (${await c.run('registers') - registers4} sent)`);
  need(await p110.run(`document.querySelector('.pondhawk-phone').innerText.includes('Connected')`), 'the call went on through the refusal');
  await audio(c, 'the call after the password change, at 901'); await c.press('Hang up'); await over(c); await over(p110);
  await dial(c, '110'); await p110.shows('110 rings', 'Incoming call', 20); await p110.press('Answer'); await c.shows('901 to 110 connects', 'Connected');
  await audio(c, '901 with its new password calling 110'); await c.press('Hang up'); await over(c); await over(p110);
} catch (e) {
  failed = true; log(`FAIL  ${e.message}`);
  for (const p of pages) await p.picture?.('failed').catch(() => {});
} finally {
  log('== Afterwards');
  await api('DELETE', '/demo/agents/ann').catch(() => {});
  await api('DELETE', '/demo/agents/bob').catch(() => {});
  const left = await api('GET', '/demo/extensions').catch(() => ({ body: null }));
  if (JSON.stringify(left.body) !== '[]') { failed = true; log(`FAIL  left in the test range: ${JSON.stringify(left.body)}`); }
  for (const p of pages) await p.close().catch(() => {});
  server.kill(); await new Promise(r => server.once('exit', r));
}
process.exit(failed ? 1 : 0);
