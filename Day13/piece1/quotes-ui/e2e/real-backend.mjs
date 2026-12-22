// REAL-BACKEND verification for Day 14 Piece 1 (not part of `ng test`, not run in CI).
//
//   E2E_EMAIL=... E2E_PASSWORD=... node e2e/real-backend.mjs <uiUrl> <apiUrl> <outDir>
//
// Nothing is mocked. Part 1 calls the real API directly from Node to record the actual contract
// (status codes, headers, error body shape, trimming, length limits). Part 2 drives the real UI in
// Chrome, through the Angular dev server proxy, against the same real API.
//
// The account is a throwaway created for this run by the person running it (environment variables
// of an isolated, temporary API instance). Credentials and tokens are held in memory only and are
// never printed or written to the evidence files.
import { chromium } from 'playwright-core';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [uiUrl, apiUrl, outDir] = process.argv.slice(2);
const { E2E_EMAIL: email, E2E_PASSWORD: password } = process.env;
if (!uiUrl || !apiUrl || !outDir || !email || !password) {
  console.error('usage: E2E_EMAIL=.. E2E_PASSWORD=.. node e2e/real-backend.mjs <uiUrl> <apiUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });

const results = { api: [], ui: [], observed: {} };
const check = (bucket, name, pass, detail = '') => {
  results[bucket].push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  [${bucket}] ${name}${detail ? '  -> ' + detail : ''}`);
};

// ---------------- Part 1: real API contract from Node ----------------
const json = { 'content-type': 'application/json' };
async function login() {
  const res = await fetch(`${apiUrl}/api/auth/login`, { method: 'POST', headers: json, body: JSON.stringify({ email, password }) });
  const body = await res.json();
  return { status: res.status, token: body.access_token, expiresIn: body.expires_in, keys: Object.keys(body).sort() };
}
const post = async (token, body) => {
  const res = await fetch(`${apiUrl}/api/quotes`, {
    method: 'POST',
    headers: { ...json, ...(token ? { authorization: `Bearer ${token}` } : {}) },
    body: JSON.stringify(body),
  });
  const text = await res.text();
  let parsed = null;
  try { parsed = JSON.parse(text); } catch { /* not JSON */ }
  return { status: res.status, location: res.headers.get('location'), type: res.headers.get('content-type'), body: parsed, www: res.headers.get('www-authenticate') };
};

const session = await login();
check('api', 'POST /api/auth/login returns 200 with access_token, refresh_token, expires_in', session.status === 200 && session.keys.join() === 'access_token,expires_in,refresh_token', `status=${session.status} keys=${session.keys}`);
const token = session.token;

const anon = await post(null, { author: 'A', text: 'T' });
check('api', 'POST without a token -> 401 (and a Bearer challenge)', anon.status === 401 && /^Bearer/i.test(anon.www ?? ''), `status=${anon.status}`);
const garbage = await post('not.a.jwt', { author: 'A', text: 'T' });
check('api', 'POST with an invalid token -> 401', garbage.status === 401, `status=${garbage.status}`);

const ok = await post(token, { author: '  Day14 Contract  ', text: '  Contract check quote.  ' });
check('api', 'valid POST -> 201 with Location /api/quotes/{id}', ok.status === 201 && ok.location === `/api/quotes/${ok.body?.id}`, `status=${ok.status} location=${ok.location}`);
check('api', '201 body is exactly { id, author, text } with trimmed values', JSON.stringify(Object.keys(ok.body ?? {}).sort()) === '["author","id","text"]' && ok.body.author === 'Day14 Contract' && ok.body.text === 'Contract check quote.', JSON.stringify(ok.body));
const stored = await (await fetch(`${apiUrl}/api/quotes/${ok.body.id}`)).json();
check('api', 'anonymous GET /api/quotes/{id} returns the stored trimmed quote', stored.author === 'Day14 Contract' && stored.text === 'Contract check quote.');

const ignoredOwner = await post(token, { author: 'Owner test', text: 'Extra fields are ignored.', ownerId: 'internal:999', id: 424242 });
check('api', 'extra body fields (ownerId, id) are ignored: 201 and server-assigned id', ignoredOwner.status === 201 && ignoredOwner.body.id !== 424242, `id=${ignoredOwner.body?.id}`);

const bad = await post(token, { author: '   ', text: '' });
results.observed.validation400 = bad.body;
check('api', 'whitespace author + empty text -> 400 problem+json with errors.author and errors.text', bad.status === 400 && /problem\+json/.test(bad.type ?? '') && Array.isArray(bad.body?.errors?.author) && Array.isArray(bad.body?.errors?.text), `status=${bad.status} errors=${JSON.stringify(bad.body?.errors)}`);
const nulls = await post(token, { author: null });
check('api', 'null author and missing text -> 400 for both fields', nulls.status === 400 && !!nulls.body?.errors?.author && !!nulls.body?.errors?.text);

const cases = [
  ['author exactly 200', { author: 'a'.repeat(200), text: 't' }, 201],
  ['author 201', { author: 'a'.repeat(201), text: 't' }, 400],
  ['text exactly 1000', { author: 'a', text: 't'.repeat(1000) }, 201],
  ['text 1001', { author: 'a', text: 't'.repeat(1001) }, 400],
  ['author 200 padded with 10 spaces each side (trim BEFORE length)', { author: ' '.repeat(10) + 'a'.repeat(200) + ' '.repeat(10), text: 't' }, 201],
  ['author 201 padded', { author: '  ' + 'a'.repeat(201) + '  ', text: 't' }, 400],
  ['author 100 emoji = 200 UTF-16 units', { author: '😀'.repeat(100), text: 't' }, 201],
  ['author 101 emoji = 202 UTF-16 units', { author: '😀'.repeat(101), text: 't' }, 400],
  ['text 500 emoji = 1000 units', { author: 'a', text: '😀'.repeat(500) }, 201],
  ['text 501 emoji = 1002 units', { author: 'a', text: '😀'.repeat(501) }, 400],
  ['author only U+FEFF (JS trim removes it, .NET does not) -> accepted', { author: '﻿', text: 't' }, 201],
  ['author only U+0085 (.NET trims it, JS trim does not) -> rejected', { author: '\u0085', text: 't' }, 400],
  ['author only NBSP U+00A0 -> rejected', { author: ' ', text: 't' }, 400],
  ['text only U+3000 ideographic space -> rejected', { author: 'a', text: '　' }, 400],
];
results.observed.boundaryCases = [];
for (const [name, body, expected] of cases) {
  const r = await post(token, body);
  results.observed.boundaryCases.push({ name, expected, actual: r.status });
  check('api', `boundary: ${name} -> ${expected}`, r.status === expected, `actual=${r.status}`);
}
const malformed = await fetch(`${apiUrl}/api/quotes`, { method: 'POST', headers: { ...json, authorization: `Bearer ${token}` }, body: '{not json' });
check('api', 'malformed JSON -> 400 (no stack trace)', malformed.status === 400 && !/at \w+\./.test(await malformed.text()), `status=${malformed.status}`);
const wrongType = await fetch(`${apiUrl}/api/quotes`, { method: 'POST', headers: { 'content-type': 'text/plain', authorization: `Bearer ${token}` }, body: 'x' });
check('api', 'non-JSON content type -> 415', wrongType.status === 415, `status=${wrongType.status}`);

// ---------------- Part 2: real UI against the real API ----------------
const browser = await chromium.launch({ channel: 'chrome', headless: true });
try {
  const page = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  const posts = [];
  const postResponses = [];
  page.on('request', (r) => {
    if (r.method() === 'POST' && r.url().endsWith('/api/quotes')) {
      posts.push({ body: r.postDataJSON(), bearer: /^Bearer /.test(r.headers()['authorization'] ?? '') });
    }
  });
  page.on('response', async (r) => {
    if (r.request().method() === 'POST' && r.url().endsWith('/api/quotes')) {
      postResponses.push({ status: r.status(), location: r.headers()['location'] ?? null });
    }
  });
  const marker = `day14-real-${Date.now().toString(36)}`;
  const active = () => page.evaluate(() => ({ name: document.activeElement?.getAttribute('formcontrolname'), type: document.activeElement?.getAttribute('type'), text: document.activeElement?.textContent?.trim().slice(0, 20) }));

  await page.goto(uiUrl);
  await page.waitForSelector('.card .author');
  const listBefore = await page.locator('.card .author').count();
  check('ui', 'anonymous: the real list loads without signing in', listBefore > 0, `${listBefore} quotes`);

  await page.locator('app-quote-create button[aria-expanded]').focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector('form.form');
  await page.locator('input[formcontrolname="author"]').focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector('.error');
  check('ui', 'empty submit: no POST reaches the real API, focus on Author', posts.length === 0 && (await active()).name === 'author');

  await page.locator('input[formcontrolname="author"]').fill('');
  await page.keyboard.insertText('  Day14 Browser  ');
  await page.locator('textarea').focus();
  await page.keyboard.insertText(`  ${marker} Small improvements lead to big results.  `);
  await page.locator('form.form button[type="submit"]').focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-quote-create [role="alert"]');
  check('ui', 'signed out: valid draft sends no POST and asks for sign-in, draft kept', posts.length === 0 && (await page.locator('textarea').inputValue()).includes(marker));

  // wrong password -> real 401 from /api/auth/login
  await page.locator('input[type="email"]').focus();
  await page.keyboard.insertText(email);
  await page.keyboard.press('Tab');
  await page.keyboard.insertText('definitely-the-wrong-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-sign-in-form [role="alert"]');
  check('ui', 'wrong password: real API answers 401, UI shows one alert, password cleared', (await page.locator('app-sign-in-form [role="alert"]').innerText()).includes('incorrect') && (await page.locator('input[type="password"]').inputValue()) === '');
  await page.keyboard.insertText(password);
  await page.keyboard.press('Enter');
  await page.waitForSelector('.session');
  check('ui', 'correct credentials: real sign-in succeeds, "Signed in." announced', (await page.locator('output.status').innerText()) === 'Signed in.');
  const storage = await page.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }) + document.cookie);
  check('ui', 'no token or credentials in localStorage, sessionStorage or cookies', !storage.includes(password) && !/eyJ/.test(storage));

  await page.locator('form.form button[type="submit"]').focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => document.querySelector('output.status')?.textContent === 'Quote created.');
  check('ui', 'REAL create: exactly one POST, bearer attached, body is exactly {author,text} trimmed',
    posts.length === 1 && posts[0].bearer && JSON.stringify(posts[0].body) === JSON.stringify({ author: 'Day14 Browser', text: `${marker} Small improvements lead to big results.` }), JSON.stringify(posts[0]?.body).slice(0, 120));
  check('ui', 'REAL create: the API answered 201 with a /api/quotes/{id} Location', postResponses[0]?.status === 201 && /^\/api\/quotes\/\d+$/.test(postResponses[0]?.location ?? ''), JSON.stringify(postResponses[0]));
  check('ui', 'success: focus returned to the Create Quote button', (await active()).text === 'Create Quote');
  await page.waitForFunction((m) => [...document.querySelectorAll('.card blockquote')].some((b) => b.textContent.includes(m)), marker);
  check('ui', 'the new quote appears in the refreshed real list exactly once', (await page.locator('.card blockquote', { hasText: marker }).count()) === 1);
  await page.screenshot({ path: join(outDir, 'real-01-created.png') });

  const persisted = await (await fetch(`${apiUrl}/api/quotes?page=1&size=100`)).json();
  check('api', 'the quote created from the UI is persisted by the real API (anonymous GET)', persisted.filter((q) => q.text.includes(marker)).length === 1 && persisted.find((q) => q.text.includes(marker)).author === 'Day14 Browser');

  await page.reload();
  await page.waitForSelector('.card .author');
  await page.locator('app-quote-create button[aria-expanded]').focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-sign-in-form');
  check('ui', 'page reload signs out (token was memory-only); the quote persists in the list', (await page.locator('.card blockquote', { hasText: marker }).count()) === 1);
} finally {
  await browser.close();
}

const all = [...results.api, ...results.ui];
const failed = all.filter((c) => !c.pass);
results.summary = { total: all.length, failed: failed.length, api: results.api.length, ui: results.ui.length };
writeFileSync(join(outDir, 'results.json'), JSON.stringify(results, null, 2));
console.log(`\n${all.length - failed.length}/${all.length} real-backend checks passed`);
process.exit(failed.length ? 1 : 0);
