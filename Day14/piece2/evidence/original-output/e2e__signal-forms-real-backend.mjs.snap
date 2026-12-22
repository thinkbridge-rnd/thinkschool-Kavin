// REAL-backend verification for Day 14 Piece 2 (Signal Forms preview). Not part of `ng test`.
//
//   E2E_EMAIL=... E2E_PASSWORD=... node e2e/signal-forms-real-backend.mjs <uiUrl> <apiUrl> <outDir>
//
// Nothing is mocked. The Signal Forms UI runs in Chrome through the Angular dev-server proxy
// against a throwaway instance of the unmodified API (temporary SQLite file, random signing key,
// throwaway account created from environment variables). Credentials and tokens stay in memory and
// are never printed or written. It checks that what the Signal Forms client sends is what the real
// API accepts, and that the client's trim-aware validators agree with the real server.
import { chromium } from 'playwright-core';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [uiUrl, apiUrl, outDir] = process.argv.slice(2);
const { E2E_EMAIL: email, E2E_PASSWORD: password } = process.env;
if (!uiUrl || !apiUrl || !outDir || !email || !password) {
  console.error('usage: E2E_EMAIL=.. E2E_PASSWORD=.. node e2e/signal-forms-real-backend.mjs <uiUrl> <apiUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });
const results = { checks: [] };
const check = (name, pass, detail = '') => {
  results.checks.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  [real] ${name}${detail ? '  -> ' + detail : ''}`);
};

// Direct calls to the real API, used as the oracle for what the server accepts.
const json = { 'content-type': 'application/json' };
const login = await (await fetch(`${apiUrl}/api/auth/login`, { method: 'POST', headers: json, body: JSON.stringify({ email, password }) })).json();
const directPost = async (body) => (await fetch(`${apiUrl}/api/quotes`, { method: 'POST', headers: { ...json, authorization: `Bearer ${login.access_token}` }, body: JSON.stringify(body) })).status;
const getQuote = async (id) => (await fetch(`${apiUrl}/api/quotes/${id}`)).json();

const browser = await chromium.launch({ channel: 'chrome', headless: true });
try {
  const page = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  const apiPosts = [];
  page.on('request', (r) => r.method() === 'POST' && r.url().endsWith('/api/quotes') && apiPosts.push(r.postDataJSON()));
  const responses = [];
  page.on('response', (r) => r.request().method() === 'POST' && r.url().endsWith('/api/quotes') && responses.push(r));

  await page.goto(uiUrl);
  await page.waitForSelector('input[name="form-version"]'); // the real list starts empty
  await page.locator('input[name="form-version"][value="signal"]').check();
  await page.locator('app-quote-create-signal button[aria-expanded]').click();
  const author = page.locator('app-quote-create-signal input[type="text"]');
  const text = page.locator('app-quote-create-signal textarea');
  const submit = page.locator('app-quote-create-signal form.form button[type="submit"]');

  // sign in through the real form
  await page.locator('input[type="email"]').fill(email);
  await page.locator('input[type="password"]').fill(password);
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-quote-create-signal .session');
  check('real sign-in through the UI (real /api/auth/login)', true);

  async function attempt(authorValue, textValue) {
    const before = apiPosts.length;
    await author.fill(authorValue);
    await text.fill(textValue);
    await submit.click();
    await page.waitForTimeout(900);
    return apiPosts.length - before;
  }

  // 1. padded valid values -> real 201, trimmed on the server
  let sent = await attempt('  Day14 Signal  ', '  Real Signal Forms quote.  \n');
  const first = await responses.at(-1);
  const created = first ? await first.json() : null;
  check('padded valid values: one POST, real 201 with id/author/text', sent === 1 && first?.status() === 201 && Boolean(created?.id), `sent=${sent} status=${first?.status()}`);
  check('payload was exactly {author,text}, already trimmed by the client', JSON.stringify(apiPosts.at(-1)) === JSON.stringify({ author: 'Day14 Signal', text: 'Real Signal Forms quote.' }), JSON.stringify(apiPosts.at(-1)));
  const stored = created ? await getQuote(created.id) : null;
  check('real GET returns the stored trimmed quote', stored?.author === 'Day14 Signal' && stored?.text === 'Real Signal Forms quote.');
  check('success: form closed and fully reset', (await page.locator('app-quote-create-signal form').count()) === 0 && (await page.locator('app-quote-create-signal output.status').innerText()).includes('Quote created'));
  await page.screenshot({ path: join(outDir, 'real-signal-01-created.png') });

  // 2. whitespace the CLIENT must reject, and the real server agrees
  for (const [name, ch] of [['U+0085 (.NET trims it)', '\u0085'], ['U+00A0', ' '], ['U+3000', '　']]) {
    await page.locator('app-quote-create-signal button[aria-expanded]').click();
    await author.waitFor();
    const n = await attempt(ch, 'Some text.');
    const serverStatus = await directPost({ author: ch, text: 'Some text.' });
    check(`author only ${name}: client blocks (0 POST), real API also answers 400`, n === 0 && serverStatus === 400, `client POSTs=${n} server=${serverStatus}`);
    await page.locator('app-quote-create-signal form button', { hasText: 'Cancel' }).click();
  }

  // 3. U+FEFF is NOT whitespace for .NET: client accepts it and the real API returns 201
  await page.locator('app-quote-create-signal button[aria-expanded]').click();
  sent = await attempt('﻿', 'Text for FEFF author.');
  check('author only U+FEFF: client sends it and the real API accepts it (201)', sent === 1 && (await responses.at(-1))?.status() === 201);

  // 4. UTF-16 boundaries: client and real server agree on both sides
  for (const [label, a, t, ok] of [
    ['author 100 emoji (200 units)', '😀'.repeat(100), 'ok', true],
    ['author 101 emoji (202 units)', '😀'.repeat(101), 'ok', false],
    ['text 500 emoji (1000 units)', 'ok', '😀'.repeat(500), true],
    ['text 501 emoji (1002 units)', 'ok', '😀'.repeat(501), false],
  ]) {
    await page.locator('app-quote-create-signal button[aria-expanded]').click();
    await author.waitFor();
    const n = await attempt(a, t);
    const lastStatus = n === 1 ? (await responses.at(-1))?.status() : null;
    const serverStatus = ok ? null : await directPost({ author: a, text: t });
    check(`${label}: ${ok ? 'client sends, real API 201' : 'client blocks, real API 400'}`, ok ? n === 1 && lastStatus === 201 : n === 0 && serverStatus === 400, `client POSTs=${n} status=${lastStatus ?? serverStatus}`);
    if (!ok) await page.locator('app-quote-create-signal form button', { hasText: 'Cancel' }).click();
  }

  // 5. real 401: a bad session is rejected by the real API and the UI asks to sign in again
  await page.locator('app-quote-create-signal button[aria-expanded]').click();
  await page.evaluate(() => undefined);
  await page.route('**/api/quotes', async (route) => {
    // Rewrite only the Authorization header so the REAL API answers with its real 401.
    if (route.request().method() === 'POST') {
      return route.continue({ headers: { ...route.request().headers(), authorization: 'Bearer not-a-valid-token' } });
    }
    return route.continue();
  });
  sent = await attempt('Kavin', 'Unauthorized attempt.');
  const r401 = await responses.at(-1);
  check('invalid token: real API answers 401, draft kept, sign-in asked again', sent === 1 && r401?.status() === 401 && (await author.inputValue()) === 'Kavin' && (await page.locator('app-quote-create-signal [role="alert"]').count()) >= 1, `status=${r401?.status()}`);
  await page.screenshot({ path: join(outDir, 'real-signal-02-401.png') });
} finally {
  await browser.close();
}
const failed = results.checks.filter((c) => !c.pass);
writeFileSync(join(outDir, 'results.json'), JSON.stringify({ ...results, summary: { checks: results.checks.length, failed: failed.length } }, null, 2));
console.log(`\n${results.checks.length - failed.length}/${results.checks.length} real-backend checks passed`);
process.exit(failed.length ? 1 : 0);
