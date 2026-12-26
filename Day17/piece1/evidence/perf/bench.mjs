// Benchmark for the live Quotes BFF/API. Usage: node bench.mjs <label> <idleMin> <cycles...>
// cycle = comma list of steps: list, login, bffhealth, apihealth. Results: JSONL in scratchpad.
import https from 'node:https';
import fs from 'node:fs';
import { execFileSync } from 'node:child_process';
const [label, idleMin, ...cycles] = process.argv.slice(2);
const BFF = 'quotes-bff.gentleground-64c313f1.centralindia.azurecontainerapps.io';
const API = 'quotes-api.gentleground-64c313f1.centralindia.azurecontainerapps.io';
const OUT = new URL(`./bench-${label}.jsonl`, import.meta.url);
const PW = execFileSync('az', ['containerapp', 'secret', 'show', '-n', 'quotes-api', '-g', 'thinkschool-rg', '--secret-name', 'test-account-password', '--query', 'value', '-o', 'tsv'], { shell: true }).toString().trim();
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

function call(host, path, method = 'GET', body) {
  return new Promise((resolve) => {
    const t0 = performance.now(); const at = new Date().toISOString(); const m = {};
    const req = https.request({ host, path, method, agent: false, headers: body ? { 'Content-Type': 'application/json', 'Content-Length': Buffer.byteLength(body) } : {} }, (res) => {
      m.ttfb = performance.now() - t0; res.resume();
      res.on('end', () => resolve({ at, status: res.statusCode, dns: m.dns, connect: m.connect, tls: m.tls, ttfb: m.ttfb, total: performance.now() - t0 }));
    });
    req.setTimeout(120000, () => req.destroy());
    req.on('socket', (s) => { s.on('lookup', () => (m.dns = performance.now() - t0)); s.on('connect', () => (m.connect = performance.now() - t0)); s.on('secureConnect', () => (m.tls = performance.now() - t0)); });
    req.on('error', (e) => resolve({ at, status: 'ERR ' + e.code, total: performance.now() - t0 }));
    if (body) req.write(body); req.end();
  });
}
const steps = {
  list: () => call(BFF, '/api/quotes?page=1&size=20'),
  login: () => call(BFF, '/api/auth/login', 'POST', JSON.stringify({ email: 'day17.test@example.com', password: PW })),
  bffhealth: () => call(BFF, '/health'),
  apihealth: () => call(API, '/health'),
};
const r = (x) => (x == null ? null : Math.round(x));
async function record(kind, cycle, order, step) {
  const x = await steps[step]();
  const row = { label, kind, cycle, order, step, at: x.at, status: x.status, dns: r(x.dns), connect: r(x.connect), tls: r(x.tls), ttfb: r(x.ttfb), total: r(x.total), waitAfterTls: x.tls != null ? r(x.ttfb - x.tls) : null };
  fs.appendFileSync(OUT, JSON.stringify(row) + '\n'); console.log(JSON.stringify(row));
}
for (const [i, c] of cycles.entries()) {
  console.log(`idle ${idleMin} min before cycle ${i + 1}: ${c}`); await sleep(Number(idleMin) * 60000);
  for (const [o, s] of c.split(',').entries()) await record('cold', i + 1, o + 1, s);
}
console.log('warm block');
for (let i = 0; i < 15; i++) { await record('warm', 0, i, 'list'); await sleep(300); }
for (let i = 0; i < 5; i++) { await record('warm', 0, i, 'login'); await sleep(300); }
for (let i = 0; i < 5; i++) { await record('warm', 0, i, 'bffhealth'); await sleep(300); }
console.log('DONE');
