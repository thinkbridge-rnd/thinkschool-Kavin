// Day 15 manual-verification helper. NOT part of the application; it is only for demonstrating the retry policy.
// Local use only: it listens on 127.0.0.1, holds no credentials and never logs headers or bodies.
//   node fault-proxy.mjs <listenPort> <controlPort> <apiPort>
//
// Sits between the Angular dev server and the real Quotes API:
//   browser -> ng serve (4315) -> this proxy (5200) -> real API (5199)
// It forwards everything untouched, except that it can answer GET /api/* with a SYNTHETIC 503.
// Every synthetic answer carries the header "X-Fault-Injected: true", so it can be told apart
// from a real backend response in DevTools and in this proxy's request log.
//
// Control (separate port, so it never mixes with /api): GET http://127.0.0.1:<controlPort>/
//   /mode/normal   forward everything
//   /mode/fail/N   answer the next N GET /api/* requests with 503, then go back to normal
//   /mode/down     answer every GET /api/* with 503 until /mode/normal
//   /status        current mode and the recent request log (JSON)
import http from 'node:http';

const [listenPort = '5200', controlPort = '5201', apiPort = '5199'] = process.argv.slice(2);
const HOST = '127.0.0.1';

let mode = { kind: 'normal', remaining: 0 };
const recent = [];

function note(entry) {
  const line = { time: new Date().toISOString().slice(11, 23), ...entry };
  recent.push(line);
  if (recent.length > 200) recent.shift();
  console.log(`${line.time} ${line.method} ${line.url} -> ${line.status} ${line.source}`);
}

// Decides whether this request gets a synthetic failure, and updates the countdown.
function shouldInject(req) {
  if (req.method !== 'GET' || !req.url.startsWith('/api/')) return false;
  if (mode.kind === 'down') return true;
  if (mode.kind === 'fail' && mode.remaining > 0) {
    mode.remaining -= 1;
    if (mode.remaining === 0) mode = { kind: 'normal', remaining: 0 };
    return true;
  }
  return false;
}

http
  .createServer((req, res) => {
    if (shouldInject(req)) {
      res.writeHead(503, {
        'content-type': 'text/plain',
        'x-fault-injected': 'true',
        'retry-after': '1',
      });
      res.end('Synthetic 503 from the Day 15 fault-injection proxy.');
      note({ method: req.method, url: req.url, status: 503, source: 'INJECTED (synthetic)' });
      return;
    }
    const upstream = http.request(
      { host: HOST, port: Number(apiPort), method: req.method, path: req.url, headers: { ...req.headers, host: `${HOST}:${apiPort}` } },
      (up) => {
        res.writeHead(up.statusCode ?? 502, up.headers);
        up.pipe(res);
        note({ method: req.method, url: req.url, status: up.statusCode, source: 'real API' });
      },
    );
    upstream.on('error', () => {
      res.writeHead(502, { 'content-type': 'text/plain', 'x-fault-upstream-down': 'true' });
      res.end('The real API is not running.');
      note({ method: req.method, url: req.url, status: 502, source: 'upstream down' });
    });
    req.pipe(upstream);
  })
  .listen(Number(listenPort), HOST, () => console.log(`fault proxy on ${HOST}:${listenPort} -> API ${HOST}:${apiPort}`));

http
  .createServer((req, res) => {
    const parts = (req.url ?? '/').split('/').filter(Boolean);
    if (parts[0] === 'mode' && parts[1] === 'normal') mode = { kind: 'normal', remaining: 0 };
    else if (parts[0] === 'mode' && parts[1] === 'down') mode = { kind: 'down', remaining: 0 };
    else if (parts[0] === 'mode' && parts[1] === 'fail' && /^[1-9]\d?$/.test(parts[2] ?? ''))
      mode = { kind: 'fail', remaining: Number(parts[2]) };
    else if (parts[0] !== 'status') {
      res.writeHead(404, { 'content-type': 'application/json' });
      res.end(JSON.stringify({ error: 'use /mode/normal, /mode/fail/N, /mode/down or /status' }));
      return;
    }
    if (parts[0] === 'mode') console.log(`${new Date().toISOString().slice(11, 23)} MODE -> ${JSON.stringify(mode)}`);
    res.writeHead(200, { 'content-type': 'application/json' });
    res.end(JSON.stringify({ mode, recent: recent.slice(-30) }, null, 2));
  })
  .listen(Number(controlPort), HOST, () => console.log(`control on ${HOST}:${controlPort}`));
