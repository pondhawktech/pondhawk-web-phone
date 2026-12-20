// Serves the published demo on this computer only.
//   dotnet publish -c Release && node serve.mjs        calls through the PBX
//   dotnet publish -c Release && node serve.mjs sim    a simulated far end
// The login comes from a private file (PHONE_PASSWORD_FILE). It never enters the repository.
// To play recordings, also set RECORDING_BUCKET, and AWS_PROFILE to a login that can read it.
import { execFile } from 'node:child_process';
import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import { homedir } from 'node:os';
import { extname, join, normalize } from 'node:path';

const root = join(import.meta.dirname, 'bin/Release/net10.0/publish/wwwroot');
const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.wasm': 'application/wasm', '.json': 'application/json' };

async function readLogin({ extension = '110', recordIncoming = false } = {}) {
  const folder = join(homedir(), '.config/pondhawk-web-phone');
  const file = extension === '110' ? process.env.PHONE_PASSWORD_FILE ?? join(folder, 'password') : join(folder, `password-${extension}`);
  if ((await stat(file)).mode & 0o077) throw new Error(`Other users can read ${file}. Run: chmod 600 ${file}`);
  return JSON.stringify({
    server: 'wss://pbx-vpn.pondhawktech.com:8089/ws', domain: 'pbx-vpn.pondhawktech.com', extension, recordIncoming,
    password: (await readFile(file, 'utf8')).trim(),
  });
}

const aws = (...args) => new Promise((resolve, reject) =>
  execFile('aws', args, (error, out, problem) => error ? reject(new Error(problem.trim() || error.message)) : resolve(out.trim())));

// Says whether a recording is there, and sends the browser to it with a link that works for 5 minutes.
// A real app does this on its server, after it has checked that this user may listen.
async function recording(key, type, response) {
  const answer = (status, headers, body) => response.writeHead(status, { 'Cache-Control': 'no-store', ...headers }).end(body);
  const bucket = process.env.RECORDING_BUCKET;
  if (!bucket) return answer(501, {}, 'Set RECORDING_BUCKET to play recordings.');
  try {
    if (type === 'wav') return answer(302, { Location: await aws('s3', 'presign', `s3://${bucket}/${key}.wav`, '--expires-in', '300') });
    // The PBX uploads this file last, so when it is there, the sound is too.
    await aws('s3api', 'head-object', '--bucket', bucket, '--key', `${key}.json`);
    answer(200, {}, '');
  } catch (error) {
    if (error.message.includes('(404)')) return answer(204);
    console.error(error.message);
    answer(502, {}, 'The recordings could not be read. See the server\'s output.');
  }
}

export async function serve(port, simulated, phone) {
  const login = simulated ? null : await readLogin(phone);
  const server = createServer(async (request, response) => {
    const send = (status, type, body) => response.writeHead(status, { 'Content-Type': type, 'Cache-Control': 'no-store' }).end(body);
    // Another site must not get the password by pointing its own name at this address.
    if (request.headers.host !== `localhost:${server.address().port}`) return send(403, 'text/plain', 'Use localhost');
    try {
      const path = decodeURIComponent(new URL(request.url, 'http://localhost').pathname);
      if (path === '/phone-login.json') return login ? send(200, types['.json'], login) : send(404, 'text/plain', 'Simulated');
      const [, key, type] = /^\/(recordings\/\d{4}\/\d\d\/\d\d\/[A-Za-z0-9-]{1,64})\.(json|wav)$/.exec(path) ?? [];
      if (key) return await recording(key, type, response);
      // A page of the app, such as /notes, is not a file. The app finds it.
      const file = extname(path) ? normalize(path) : '/index.html';
      send(200, types[extname(file)] ?? 'application/octet-stream', await readFile(join(root, file)));
    } catch { send(404, 'text/plain', 'Not found'); }
  });
  await new Promise((resolve, reject) => server.once('error', reject).listen(port, 'localhost', resolve));
  return server;
}

if (process.argv[1] === import.meta.filename) {
  const server = await serve(Number(process.env.PORT ?? 5198), process.argv[2] === 'sim');
  console.log(`Open http://localhost:${server.address().port}. Press Ctrl+C to stop.`);
}
