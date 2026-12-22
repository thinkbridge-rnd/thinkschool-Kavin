// Regression browser check for the stale "Discard and switch" confirmation (found in manual review).
//
//   node e2e/stale-confirmation.mjs <baseUrl> <outDir>
//
// Real Chrome, real keyboard events, API MOCKED at the network layer (fake token). Runs the manual
// reproduction for BOTH form implementations: typed valid draft, switch attempt left pending,
// offline submit (network failure), then a successful submit. Also checks cancel.
import { chromium } from 'playwright-core';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [baseUrl, outDir] = process.argv.slice(2);
if (!baseUrl || !outDir) {
  console.error('usage: node e2e/stale-confirmation.mjs <baseUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });
const results = { checks: [] };
const check = (name, pass, detail = '') => {
  results.checks.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`);
};

const api = { posts: [], mode: 'ok' };
async function installRoutes(page) {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ access_token: 'fake-access-token-for-review', refresh_token: 'x', expires_in: 900 }) }));
  await page.route('**/api/quotes**', async (route) => {
    const request = route.request();
    if (request.method() === 'GET') return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    api.posts.push(request.postDataJSON());
    if (api.mode === 'offline') return route.abort('internetdisconnected');
    return route.fulfill({ status: 201, contentType: 'application/json', body: JSON.stringify({ id: api.posts.length, ...request.postDataJSON() }) });
  });
}
const F = { reactive: 'app-quote-create', signal: 'app-quote-create-signal' };
const radio = (v) => `input[name="form-version"][value="${v}"]`;
const wait = (page, ms = 400) => page.waitForTimeout(ms);
const counts = (page) => page.evaluate(() => ({
  confirm: document.querySelectorAll('.confirm').length,
  reactive: document.querySelectorAll('app-quote-create').length,
  signal: document.querySelectorAll('app-quote-create-signal').length,
  checked: document.querySelector('input[name="form-version"]:checked')?.value,
  panel: document.querySelectorAll('form.form').length,
}));

const browser = await chromium.launch({ channel: 'chrome', headless: true });
try {
  for (const v of ['reactive', 'signal']) {
    const other = v === 'reactive' ? 'signal' : 'reactive';
    const page = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
    await installRoutes(page);
    api.posts.length = 0;
    api.mode = 'ok';
    await page.goto(baseUrl);
    await page.waitForSelector(radio('reactive'));
    if (v === 'signal') {
      await page.locator(radio('reactive')).focus();
      await page.keyboard.press('ArrowRight');
      await wait(page);
    }
    await page.locator(`${F[v]} button[aria-expanded]`).click();
    await page.locator('input[type="email"]').fill('person@example.test');
    await page.locator('input[type="password"]').fill('not-a-real-password');
    await page.keyboard.press('Enter');
    await page.waitForSelector(`${F[v]} .session`);
    await page.locator(`${F[v]} input[type="text"]`).fill('Kavin');
    await page.locator(`${F[v]} textarea`).fill('A good engineer understands the code before trusting it.');

    // switch attempt left pending
    await page.locator(radio(v)).focus();
    await page.keyboard.press(v === 'signal' ? 'ArrowLeft' : 'ArrowRight');
    await wait(page);
    let c = await counts(page);
    check(`${v}: switch attempt with a valid draft shows the confirmation`, c.confirm === 1 && c.checked === v && c[v] === 1 && c[other] === 0, JSON.stringify(c));

    // offline submit: fails, draft and confirmation stay
    api.mode = 'offline';
    await page.locator(`${F[v]} button[type="submit"]`).click();
    await page.waitForSelector(`${F[v]} [role="alert"]`);
    await wait(page);
    c = await counts(page);
    check(`${v}: offline submit fails, keeps the draft and the pending confirmation (expected)`, c.confirm === 1 && (await page.locator(`${F[v]} input[type="text"]`).inputValue()) === 'Kavin' && api.posts.length === 1, JSON.stringify({ ...c, posts: api.posts.length }));
    await page.screenshot({ path: join(outDir, `${v}-1-offline-failed.png`) });

    // restore connectivity, submit successfully
    api.mode = 'ok';
    await page.locator(`${F[v]} button[type="submit"]`).click();
    await page.waitForFunction((sel) => document.querySelector(sel)?.textContent.includes('Quote created'), `${F[v]} output.status`);
    await wait(page, 700);
    c = await counts(page);
    await page.screenshot({ path: join(outDir, `${v}-2-after-success.png`) });
    check(`${v}: success closes the form, creates exactly one more quote (2 POSTs in total)`, c.panel === 0 && api.posts.length === 2, JSON.stringify({ ...c, posts: api.posts.length }));
    check(`${v}: success CLEARS the stale confirmation`, c.confirm === 0, `confirm=${c.confirm}`);
    check(`${v}: success does not switch versions (still ${v}, one form, radio unchanged)`, c.checked === v && c[v] === 1 && c[other] === 0, JSON.stringify(c));

    // cancel also clears an obsolete confirmation
    await page.locator(`${F[v]} button[aria-expanded]`).click();
    await page.locator(`${F[v]} input[type="text"]`).fill('Another draft');
    await page.locator(radio(v)).focus();
    await page.keyboard.press(v === 'signal' ? 'ArrowLeft' : 'ArrowRight');
    await wait(page);
    check(`${v}: second switch attempt shows the confirmation`, (await counts(page)).confirm === 1);
    await page.locator(`${F[v]} form button`, { hasText: 'Cancel' }).click();
    await wait(page, 700);
    c = await counts(page);
    check(`${v}: Cancel clears the obsolete confirmation, no switch`, c.confirm === 0 && c.checked === v && c[v] === 1 && c[other] === 0, JSON.stringify(c));
    await page.context().close();
  }
} finally {
  await browser.close();
}
const failed = results.checks.filter((c) => !c.pass);
writeFileSync(join(outDir, 'results.json'), JSON.stringify({ ...results, summary: { checks: results.checks.length, failed: failed.length } }, null, 2));
console.log(`\n${results.checks.length - failed.length}/${results.checks.length} checks passed`);
process.exit(failed.length ? 1 : 0);
