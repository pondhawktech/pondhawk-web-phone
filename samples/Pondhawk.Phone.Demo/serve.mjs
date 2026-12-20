// Serves the published demo on this computer only.
//   dotnet publish -c Release && node serve.mjs        calls through the PBX
//   dotnet publish -c Release && node serve.mjs sim    a simulated far end
// The login comes from a private file (PHONE_PASSWORD_FILE). It never enters the repository.
import { createServer } from 'node:http';
import { readFile, stat } from 'node:fs/promises';
import { homedir } from 'node:os';
import { extname, join, normalize } from 'node:path';

const root = join(import.meta.dirname, 'bin/Release/net10.0/publish/wwwroot');
const types = { '.html': 'text/html', '.js': 'text/javascript', '.css': 'text/css', '.wasm': 'application/wasm', '.json': 'application/json' };

async function readLogin() {
  const file = process.env.PHONE_PASSWORD_FILE ?? join(homedir(), '.config/pondhawk-web-phone/password');
  if ((await stat(file)).mode & 0o077) throw new Error(`Other users can read ${file}. Run: chmod 600 ${file}`);
  return JSON.stringify({
    server: 'wss://pbx-vpn.pondhawktech.com:8089/ws', domain: 'pbx-vpn.pondhawktech.com', extension: '110',
    password: (await readFile(file, 'utf8')).trim(),
  });
}

export async function serve(port, simulated) {
  const login = simulated ? null : await readLogin();
  const server = createServer(async (request, response) => {
    const send = (status, type, body) => response.writeHead(status, { 'Content-Type': type, 'Cache-Control': 'no-store' }).end(body);
    // Another site must not get the password by pointing its own name at this address.
    if (request.headers.host !== `localhost:${server.address().port}`) return send(403, 'text/plain', 'Use localhost');
    try {
      const path = decodeURIComponent(new URL(request.url, 'http://localhost').pathname);
      if (path === '/phone-login.json') return login ? send(200, types['.json'], login) : send(404, 'text/plain', 'Simulated');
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
