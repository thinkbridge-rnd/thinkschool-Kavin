// AUTOMATED verification for Day 16 Piece 2 (not part of `ng test`, not run in CI).
// This is NOT the human manual verification: that stays PENDING in Day16/piece2/MANUAL-TESTING.md.
//
//   E2E_EMAIL=... E2E_PASSWORD=... node e2e/store-browser.mjs <uiUrl> <apiUrl> <outDir>
//
// Part 1 probes the real list/detail/create contract from Node against an ISOLATED API.
// Part 2 drives the real Angular dev build in system Chrome (through the dev-server proxy to the
// same isolated API) and checks the QuotesStore behaviour: loading, local search, refresh that
// keeps the list, refresh and initial failures (forced with page.route), retry, overlapping
// requests and Back from the detail page. Credentials stay in memory and are never printed.
import { chromium } from 'playwright-core';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';
import { createRequire } from 'node:module';

const AXE_PATH = createRequire(import.meta.url).resolve('axe-core/axe.min.js');

const [uiUrl, apiUrl, outDir] = process.argv.slice(2);
const { E2E_EMAIL: email, E2E_PASSWORD: password } = process.env;
if (!uiUrl || !apiUrl || !outDir || !email || !password) {
  console.error(
    'usage: E2E_EMAIL=.. E2E_PASSWORD=.. node e2e/store-browser.mjs <uiUrl> <apiUrl> <outDir>',
  );
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });

const results = { api: [], ui: [] };
const check = (bucket, name, pass, detail = '') => {
  results[bucket].push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  [${bucket}] ${name}${detail ? '  -> ' + detail : ''}`);
};
const json = { 'Content-Type': 'application/json' };
const probe = [];

// ---------------- Part 1: real contract from Node ----------------
const login = await fetch(`${apiUrl}/api/auth/login`, {
  method: 'POST',
  headers: json,
  body: JSON.stringify({ email, password }),
});
const token = (await login.json()).access_token;
check('api', 'login returns 200 and a token', login.status === 200 && typeof token === 'string');
const auth = { ...json, Authorization: `Bearer ${token}` };

const SEED = [
  { author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.' },
  {
    author: 'Grace Hopper',
    text: 'The most dangerous phrase is: we have always done it this way.',
  },
  { author: 'Alan Turing', text: 'We can only see a short distance ahead.' },
];
const before = await (await fetch(`${apiUrl}/api/quotes?page=1&size=20`)).json();
if (before.length === 0) {
  for (const q of SEED) {
    const res = await fetch(`${apiUrl}/api/quotes`, {
      method: 'POST',
      headers: auth,
      body: JSON.stringify(q),
    });
    const body = await res.json();
    probe.push(
      `POST /api/quotes [Bearer token] ${JSON.stringify(q.author)} -> ${res.status} ${res.headers.get('location')} keys=${Object.keys(body).sort()}`,
    );
  }
}
const noAuth = await fetch(`${apiUrl}/api/quotes`, {
  method: 'POST',
  headers: json,
  body: JSON.stringify(SEED[0]),
});
probe.push(`POST /api/quotes [no Authorization header] -> ${noAuth.status}`);
check('api', 'POST without a token is 401', noAuth.status === 401, `status=${noAuth.status}`);

const list = await fetch(`${apiUrl}/api/quotes?page=1&size=20`);
const listBody = await list.json();
probe.push(
  `GET /api/quotes?page=1&size=20 [no Authorization header] -> ${list.status} ${list.headers.get('content-type')}`,
);
probe.push(`  body: ${JSON.stringify(listBody)}`);
probe.push(
  `  array=${Array.isArray(listBody)} count=${listBody.length} keys=${[...new Set(listBody.flatMap((q) => Object.keys(q)))].sort()} idType=${typeof listBody[0]?.id}`,
);
check(
  'api',
  'GET list without a token is a 200 bare array',
  list.status === 200 && Array.isArray(listBody),
);
check(
  'api',
  'list items have exactly id, author, text',
  listBody.every(
    (q) => Object.keys(q).sort().join() === 'author,id,text' && typeof q.id === 'number',
  ),
);
check(
  'api',
  'no items/totalCount wrapper fields',
  !('items' in listBody) && !('totalCount' in listBody),
);

for (const [page, size] of [
  [1, 2],
  [2, 2],
  [99, 20],
]) {
  const res = await fetch(`${apiUrl}/api/quotes?page=${page}&size=${size}`);
  const body = await res.json();
  probe.push(
    `GET /api/quotes?page=${page}&size=${size} -> ${res.status} count=${body.length} ids=${JSON.stringify(body.map((q) => q.id))}`,
  );
}
const noQuery = await (await fetch(`${apiUrl}/api/quotes`)).json();
probe.push(
  `GET /api/quotes (no query) -> default size is ${noQuery.length <= 10 ? '<=10' : '>10'} (count=${noQuery.length}); the UI always sends page and size explicitly`,
);
for (const q of ['size=101', 'size=0', 'page=0', 'page=abc']) {
  const res = await fetch(`${apiUrl}/api/quotes?${q}`);
  probe.push(`GET /api/quotes?${q} -> ${res.status}`);
}
const one = await fetch(`${apiUrl}/api/quotes/${listBody[0].id}`);
probe.push(
  `GET /api/quotes/${listBody[0].id} [no Authorization header] -> ${one.status} ${JSON.stringify(await one.json())}`,
);
writeFileSync(
  join(outDir, 'live-api-probe.txt'),
  [
    `# Day 16 Piece 2 live contract probe: isolated API, temporary SQLite file. Token and password are not recorded.`,
    ...probe,
    '',
  ].join('\n'),
);

// ---------------- Part 2: real browser ----------------
const browser = await chromium.launch({ channel: 'chrome', headless: true });
const LIST = (u) => new URL(u).pathname === '/api/quotes' && !/\/api\/quotes\/\d/.test(u);

async function newPage() {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  const listCalls = [];
  page.on('request', (r) => {
    if (r.method() === 'GET' && LIST(r.url())) listCalls.push(new URL(r.url()).search);
  });
  return { context, page, listCalls };
}
const cards = (page) => page.locator('.card .author');
const authors = async (page) => (await cards(page).allInnerTexts()).map((t) => t.trim());
const waitCards = (page, n) =>
  page.waitForFunction((c) => document.querySelectorAll('.card .author').length === c, n, {
    timeout: 10000,
  });

try {
  // ---- A. first load, bare array, exact query, local search makes no requests ----
  {
    const { context, page, listCalls } = await newPage();
    await page.goto(`${uiUrl}/quotes`);
    await waitCards(page, 3);
    check(
      'ui',
      'A1 first load shows 3 cards from the bare array',
      (await cards(page).count()) === 3,
    );
    check(
      'ui',
      'A2 exactly one list GET with page=1&size=20',
      listCalls.length === 1 && listCalls[0] === '?page=1&size=20',
      JSON.stringify(listCalls),
    );
    await page.fill('#search', 'HOPPER');
    await waitCards(page, 1);
    check(
      'ui',
      'A3 search is case-insensitive and filters by author',
      (await authors(page)).join() === 'Grace Hopper',
    );
    await page.fill('#search', 'short distance');
    await waitCards(page, 1);
    check('ui', 'A4 search matches quote text', (await authors(page)).join() === 'Alan Turing');
    await page.fill('#search', 'zzz-nothing');
    await page.getByText('No matching quotes').waitFor({ timeout: 5000 });
    check(
      'ui',
      'A5 no match shows "No matching quotes", not the empty-API state',
      (await page.getByText('No quotes yet').count()) === 0,
    );
    await page.getByRole('button', { name: 'Clear search' }).first().click();
    await waitCards(page, 3);
    check('ui', 'A6 clearing search restores all cards', (await cards(page).count()) === 3);
    check(
      'ui',
      'A7 typing, no match and clearing made no further list GET',
      listCalls.length === 1,
      JSON.stringify(listCalls),
    );
    check(
      'ui',
      'A8 tab title shows the filtered count',
      (await page.title()) === 'Quotes Explorer (3)',
      await page.title(),
    );
    await context.close();
  }

  // ---- B. refresh keeps the list; failed refresh keeps the list and shows a banner ----
  {
    const { context, page, listCalls } = await newPage();
    await page.goto(`${uiUrl}/quotes`);
    await waitCards(page, 3);

    let release;
    const gate = new Promise((r) => (release = r));
    await page.route('**/api/quotes?*', async (route) => {
      await gate;
      await route.continue();
    });
    await page.getByRole('button', { name: 'Refresh quotes' }).click();
    await page.waitForTimeout(300);
    check(
      'ui',
      'B1 during a refresh the cards stay visible (no skeleton)',
      (await cards(page).count()) === 3 && (await page.locator('.skeleton').count()) === 0,
    );
    check(
      'ui',
      'B2 the refresh button is disabled while the request is open',
      await page.getByRole('button', { name: 'Refresh quotes' }).isDisabled(),
    );
    release();
    await page.waitForFunction(
      () => !document.querySelector('button[aria-label="Refresh quotes"]').disabled,
      null,
      { timeout: 10000 },
    );
    check(
      'ui',
      'B3 after the answer the button is enabled again and 3 cards remain',
      (await cards(page).count()) === 3,
    );
    await page.unroute('**/api/quotes?*');

    await page.route('**/api/quotes?*', (route) =>
      route.fulfill({
        status: 500,
        contentType: 'application/json',
        body: '{"secret":"stack trace"}',
      }),
    );
    await page.getByRole('button', { name: 'Refresh quotes' }).click();
    await page.locator('.refresh-failed').waitFor({ timeout: 15000 });
    const banner = await page.locator('.refresh-failed').innerText();
    check(
      'ui',
      'B4 failed refresh shows a banner and keeps the 3 cards',
      (await cards(page).count()) === 3 && banner.includes("Couldn't refresh quotes"),
      banner.replace(/\s+/g, ' '),
    );
    check(
      'ui',
      'B5 the response body is never shown',
      !(await page.content()).includes('stack trace'),
    );
    await page.unroute('**/api/quotes?*');
    await page.locator('.refresh-failed button').click();
    await page.locator('.refresh-failed').waitFor({ state: 'detached', timeout: 10000 });
    check(
      'ui',
      'B6 Try again clears the banner and keeps the list',
      (await cards(page).count()) === 3,
    );
    await context.close();
  }

  // ---- C. initial failure then retry ----
  {
    const { context, page } = await newPage();
    let fail = true;
    await page.route('**/api/quotes?*', (route) =>
      fail
        ? route.fulfill({ status: 500, contentType: 'application/json', body: '{}' })
        : route.continue(),
    );
    await page.goto(`${uiUrl}/quotes`);
    await page.getByText("Couldn't load quotes").waitFor({ timeout: 15000 });
    check(
      'ui',
      'C1 initial failure shows the error state with no cards',
      (await cards(page).count()) === 0,
    );
    fail = false;
    await page.getByRole('button', { name: 'Try again' }).click();
    await waitCards(page, 3);
    check(
      'ui',
      'C2 Try again after an initial failure loads the quotes',
      (await cards(page).count()) === 3,
    );
    await context.close();
  }

  // ---- D. list -> detail -> Back keeps the list and search, revalidates once ----
  {
    const { context, page, listCalls } = await newPage();
    await page.goto(`${uiUrl}/quotes`);
    await waitCards(page, 3);
    await page.fill('#search', 'hopper');
    await waitCards(page, 1);
    await page.locator('a.card-hit').first().click();
    await page.waitForURL('**/login**');
    await page.fill('input[type="email"]', email);
    await page.fill('input[type="password"]', password);
    await page.click('button[type="submit"]');
    await page.locator('.detail-id').first().waitFor({ timeout: 10000 });
    const callsBefore = listCalls.length;
    await page.goBack();
    await page.locator('.card .author').first().waitFor({ timeout: 5000 });
    check(
      'ui',
      'D1 Back shows the held list immediately with no skeleton',
      (await page.locator('.skeleton').count()) === 0 && (await cards(page).count()) === 1,
    );
    check(
      'ui',
      'D2 the search term survived the detail visit',
      (await page.inputValue('#search')) === 'hopper',
    );
    await page.waitForTimeout(500);
    check(
      'ui',
      'D3 Back made exactly one revalidating list GET',
      listCalls.length - callsBefore === 1,
      `${listCalls.length - callsBefore}`,
    );

    // ---- E. overlapping requests: a held refresh is superseded by the create-triggered one ----
    await page.fill('#search', '');
    await waitCards(page, 3);
    let hold;
    const gate = new Promise((r) => (hold = r));
    let first = true;
    await page.route('**/api/quotes?*', async (route) => {
      if (first) {
        first = false;
        await gate; // the older request: held, and (once superseded) cancelled by the browser
        await route.continue().catch(() => {});
      } else {
        await route.continue();
      }
    });
    await page.getByRole('button', { name: 'Refresh quotes' }).click();
    await page.waitForTimeout(300);
    await page.locator('app-quote-create button[aria-expanded]').click();
    await page.fill('input[formcontrolname="author"]', 'Kavin');
    await page.fill('textarea', 'Concurrency check quote.');
    await page.locator('form.form button[type="submit"]').click();
    await waitCards(page, 4);
    check(
      'ui',
      'E1 the create-triggered refresh shows the new quote (4 cards)',
      (await cards(page).count()) === 4,
    );
    hold();
    await page.waitForTimeout(500);
    check(
      'ui',
      'E2 the older held response did not overwrite the newer list',
      (await cards(page).count()) === 4,
    );
    await page.screenshot({ path: join(outDir, 'automated-after-create.png') });
    await context.close();
  }

  // ---- F. SIMULATED contract mismatch (page.route returns 200 with a wrong body). The real
  //         backend cannot send this: QuoteResponse is { int Id, string Author, string Text }. ----
  {
    const { context, page, listCalls } = await newPage();
    const pageErrors = [];
    page.on('pageerror', (e) => pageErrors.push(e.message));
    const total = (await (await fetch(`${apiUrl}/api/quotes?page=1&size=20`)).json()).length;
    const MALFORMED = JSON.stringify([{ id: 1, authorName: 'Kavin', text: 'Wrong contract' }]);
    let mode = 'malformed';
    await page.route('**/api/quotes?*', (route) =>
      mode === 'malformed'
        ? route.fulfill({ status: 200, contentType: 'application/json', body: MALFORMED })
        : route.continue(),
    );
    await page.goto(`${uiUrl}/quotes`);
    await page.getByText("Couldn't load quotes").waitFor({ timeout: 15000 });
    const text = await page.locator('[role="alert"]').innerText();
    check(
      'ui',
      'F1 [SIMULATED] malformed 200 on first load shows the friendly error, no cards',
      (await cards(page).count()) === 0 && text.includes('unexpected response'),
      text.replace(/s+/g, ' '),
    );
    check(
      'ui',
      'F2 [SIMULATED] it is not shown as 404 / not found and was not retried',
      !/404|not found/i.test(text) && listCalls.length === 1,
      JSON.stringify(listCalls),
    );
    await page.fill('#search', 'kavin');
    check(
      'ui',
      'F3 [SIMULATED] typing a search after malformed data throws no page error',
      pageErrors.length === 0,
      pageErrors.join('; '),
    );
    await page.fill('#search', '');
    mode = 'real';
    await page.getByRole('button', { name: 'Try again' }).click();
    await waitCards(page, total);
    check(
      'ui',
      'F4 [SIMULATED] Try again with the real API recovers to all cards',
      (await cards(page).count()) === total,
    );

    mode = 'malformed';
    await page.getByRole('button', { name: 'Refresh quotes' }).click();
    await page.locator('.refresh-failed').waitFor({ timeout: 15000 });
    check(
      'ui',
      'F5 [SIMULATED] malformed refresh keeps all valid cards and shows the banner',
      (await cards(page).count()) === total &&
        (await page.locator('.refresh-failed').innerText()).includes('unexpected response'),
    );
    await page.fill('#search', 'grace');
    await waitCards(page, 1);
    check(
      'ui',
      'F6 [SIMULATED] searching the preserved list still works, no page error',
      (await authors(page)).join() === 'Grace Hopper' && pageErrors.length === 0,
      pageErrors.join('; '),
    );
    await page.fill('#search', '');
    await waitCards(page, total);
    await page.addScriptTag({ path: AXE_PATH });
    const axeResult = await page.evaluate(() =>
      window.axe.run(document, {
        runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'],
      }),
    );
    check(
      'ui',
      'F7 axe: the page with the refresh-failure banner has no violations',
      axeResult.violations.length === 0,
      axeResult.violations.map((v) => v.id + '(' + v.impact + ')').join(', '),
    );
    await page.screenshot({ path: join(outDir, 'automated-simulated-refresh-banner.png') });
    mode = 'real';
    await page.locator('.refresh-failed button').click();
    await page.locator('.refresh-failed').waitFor({ state: 'detached', timeout: 10000 });
    check(
      'ui',
      'F8 [SIMULATED] Try again with the real API clears the banner',
      (await cards(page).count()) === total,
    );
    await context.close();
  }
} finally {
  await browser.close();
}

const failed = [...results.api, ...results.ui].filter((c) => !c.pass);
writeFileSync(join(outDir, 'store-browser-results.json'), JSON.stringify(results, null, 2));
console.log(
  `\n${results.api.length + results.ui.length - failed.length}/${results.api.length + results.ui.length} checks passed`,
);
process.exit(failed.length === 0 ? 0 : 1);
