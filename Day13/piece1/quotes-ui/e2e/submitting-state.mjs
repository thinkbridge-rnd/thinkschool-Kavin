// Observes Signal Forms field state DURING a submission (manual-review question), in real Chrome.
//
//   node e2e/submitting-state.mjs <baseUrl> <outDir>
//
// API MOCKED (fake token). The POST is held open on a gate so the state can be read while
// `submitting()` is true, then the request is failed (503) so the state after the readonly lock is lifted can be
// read from the same form. Dev server only (`ng.getComponent`).
import { chromium } from 'playwright-core';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [baseUrl, outDir] = process.argv.slice(2);
if (!baseUrl || !outDir) {
  console.error('usage: node e2e/submitting-state.mjs <baseUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });
const results = { checks: [], states: {} };
const check = (name, pass, detail = '') => {
  results.checks.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`);
};

let release;
const gate = new Promise((r) => (release = r));
const read = (page) => page.evaluate(() => {
  const f = window.ng.getComponent(document.querySelector('app-quote-create-signal')).quoteForm;
  const one = (x) => ({ value: x().value(), dirty: x().dirty(), touched: x().touched(), invalid: x().invalid(), readonly: x().readonly(), submitting: x().submitting() });
  return { author: one(f.author), text: one(f.text), form: { dirty: f().dirty(), touched: f().touched(), invalid: f().invalid(), readonly: f().readonly(), submitting: f().submitting() } };
});

const browser = await chromium.launch({ channel: 'chrome', headless: true });
try {
  const page = await (await browser.newContext({ viewport: { width: 1280, height: 900 } })).newPage();
  await page.route('**/api/auth/login', (r) => r.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ access_token: 'fake-access-token-for-review', refresh_token: 'x', expires_in: 900 }) }));
  await page.route('**/api/quotes**', async (route) => {
    if (route.request().method() === 'GET') return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    await gate;
    return route.fulfill({ status: 503, contentType: 'application/problem+json', body: '{}' });
  });
  await page.goto(baseUrl);
  await page.locator('input[name="form-version"][value="reactive"]').focus();
  await page.keyboard.press('ArrowRight');
  await page.locator('app-quote-create-signal button[aria-expanded]').click();
  await page.locator('input[type="email"]').fill('person@example.test');
  await page.locator('input[type="password"]').fill('not-a-real-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-quote-create-signal .session');
  await page.locator('app-quote-create-signal input[type="text"]').focus();
  await page.keyboard.type('Kavin');
  await page.locator('app-quote-create-signal textarea').focus();
  await page.keyboard.type('Some quote text.');
  await page.waitForTimeout(300);
  results.states.beforeSubmit = await read(page);

  await page.locator('app-quote-create-signal button[type="submit"]').click();
  await page.waitForFunction(() => window.ng.getComponent(document.querySelector('app-quote-create-signal')).quoteForm().submitting());
  await page.waitForTimeout(300);
  results.states.whileSubmitting = await read(page);
  release();
  await page.waitForSelector('app-quote-create-signal [role="alert"]');
  await page.waitForTimeout(400);
  results.states.afterFailure = await read(page);

  const b = results.states.beforeSubmit, d = results.states.whileSubmitting, a = results.states.afterFailure;
  check('before submit: fields dirty+touched, valid, not readonly', b.author.dirty && b.author.touched && !b.author.invalid && !b.author.readonly && b.text.dirty);
  check('while submitting: both fields readonly=true (the schema readonly() rule)', d.author.readonly && d.text.readonly && d.form.submitting && d.author.submitting);
  check('while submitting: field dirty=false, touched=false, invalid=false although values are unchanged', !d.author.dirty && !d.author.touched && !d.author.invalid && d.author.value === 'Kavin' && !d.text.dirty && !d.text.touched);
  check('while submitting: root form touched=true, dirty=false, invalid=false, root itself is NOT readonly', d.form.touched && !d.form.dirty && !d.form.invalid && !d.form.readonly);
  check('after the failed request: readonly lifted and the real state is back (dirty, touched, valid), draft kept', !a.author.readonly && a.author.dirty && a.author.touched && !a.author.invalid && a.form.dirty && a.form.touched && !a.form.submitting && a.author.value === 'Kavin');
} finally {
  await browser.close();
}
const failed = results.checks.filter((c) => !c.pass);
writeFileSync(join(outDir, 'results.json'), JSON.stringify({ ...results, summary: { checks: results.checks.length, failed: failed.length } }, null, 2));
console.log(`\n${results.checks.length - failed.length}/${results.checks.length} checks passed`);
process.exit(failed.length ? 1 : 0);
