// Runs the published check in headless Chrome, with a fake microphone.
//   dotnet publish -c Release && node check.mjs [denied] [lines] [blind] [attended] [recording] [connection]
// The login comes from a private file. Only one phone can hold the extension, so checks run one after another.
import { createServer } from 'node:http';
import { readFile, stat, mkdtemp, rm } from 'node:fs/promises';
import { spawn } from 'node:child_process';
import { homedir, tmpdir } from 'node:os';
import { extname, join, normalize } from 'node:path';

const root = join(import.meta.dirname, 'bin/Release/net10.0/publish/wwwroot');
const passwordFile = process.env.PHONE_PASSWORD_FILE ?? join(homedir(), '.config/pondhawk-web-phone/password');
const types = { '.html': 'text/html', '.js': 'text/javascript', '.wasm': 'application/wasm', '.json': 'application/json' };
const suites = process.argv.length > 2 ? process.argv.slice(2) : ['denied', 'lines', 'blind', 'attended', 'recording', 'connection'];

if ((await stat(passwordFile)).mode & 0o077) { console.error(`Other users can read ${passwordFile}. Run: chmod 600 ${passwordFile}`); process.exit(2); }
const login = JSON.stringify({
  server: 'wss://pbx-vpn.pondhawktech.com:8089/ws', domain: 'pbx-vpn.pondhawktech.com', extension: '110',
  password: (await readFile(passwordFile, 'utf8')).trim(),
});

let finish;
const server = createServer(async (request, response) => {
  const send = (status, type, body) => response.writeHead(status, { 'Content-Type': type, 'Cache-Control': 'no-store' }).end(body);
  try {
    // Another site must not get the password by pointing its own name at this address.
    if (request.headers.host !== `localhost:${server.address().port}`) return send(403, 'text/plain', 'Use localhost');
    const path = new URL(request.url, 'http://localhost').pathname;
    if (path === '/config') return send(200, 'application/json', login);
    if (path === '/result') {
      let body = ''; for await (const chunk of request) body += chunk;
      send(204, 'text/plain'); return finish(JSON.parse(body));
    }
    const file = normalize(path === '/' ? '/index.html' : decodeURIComponent(path));
    send(200, types[extname(file)] ?? 'application/octet-stream', await readFile(join(root, file)));
  } catch { send(404, 'text/plain', 'Not found'); }
});
await new Promise(r => server.listen(0, 'localhost', r));

let passed = true;
for (const suite of suites) {
  const finished = new Promise(r => { finish = r; });
  const profile = await mkdtemp(join(tmpdir(), 'web-phone-'));
  const chrome = spawn('google-chrome', ['--headless=new', '--no-first-run', `--user-data-dir=${profile}`,
    '--use-fake-device-for-media-stream', suite === 'denied' ? '--deny-permission-prompts' : '--use-fake-ui-for-media-stream',
    '--autoplay-policy=no-user-gesture-required', `http://localhost:${server.address().port}/?${suite}`], { stdio: 'ignore' });
  const result = await Promise.race([finished, new Promise(r => setTimeout(r, 100000, { passed: false, log: `FAIL  ${suite}: no result in 100 s` }))]);
  chrome.kill(); await new Promise(r => chrome.once('exit', r));
  await rm(profile, { recursive: true, force: true, maxRetries: 10, retryDelay: 200 }).catch(() => {});
  console.log(result.log); passed &&= result.passed;
}
process.exit(passed ? 0 : 1);
