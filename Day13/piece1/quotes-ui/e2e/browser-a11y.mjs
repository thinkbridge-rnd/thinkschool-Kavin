// Browser verification for Day 14 Piece 1 (not part of `ng test`, not run in CI).
//
//   node e2e/browser-a11y.mjs <baseUrl> <outDir>
//
// Drives the real Angular dev build in the system Chrome with REAL keyboard events (Playwright
// dispatches trusted key presses) and runs axe-core at each UI state. The Quotes API is MOCKED at
// the browser network layer (page.route), so this proves UI behaviour and accessibility rules only.
// It does not prove the real API contract (see the real-backend run) and it is not a screen-reader
// test. The access token below is a fake placeholder; no real credential is used or printed.
import { chromium } from 'playwright-core';
import { createRequire } from 'node:module';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const require = createRequire(import.meta.url);
const AXE_PATH = require.resolve('axe-core/axe.min.js');
const [baseUrl, outDir] = process.argv.slice(2);
if (!baseUrl || !outDir) {
  console.error('usage: node e2e/browser-a11y.mjs <baseUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });

const FAKE_TOKEN = 'fake-access-token-for-browser-tests';
const AXE_TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];
const results = { axe: [], checks: [], summary: {} };

const check = (name, pass, detail = '') => {
  results.checks.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`);
};

// ---------- mocked API ----------
const quotes = [
  { id: 1, author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.' },
  { id: 2, author: 'Grace Hopper', text: 'The most dangerous phrase is: we have always done it this way.' },
];
const api = { posts: [], gets: 0, authHeaderOnPost: [], postHandler: null, loginStatus: 200 };

async function installRoutes(page) {
  await page.route('**/api/auth/login', async (route) => {
    if (api.loginStatus !== 200) {
      return route.fulfill({ status: api.loginStatus, body: '' });
    }
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ access_token: FAKE_TOKEN, refresh_token: 'ignored', expires_in: 900 }),
    });
  });
  await page.route('**/api/quotes**', async (route) => {
    const request = route.request();
    if (request.method() === 'GET') {
      api.gets++;
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(quotes) });
    }
    api.posts.push(request.postDataJSON());
    // Record only WHETHER a bearer header is present, never its value.
    api.authHeaderOnPost.push(/^Bearer /.test(request.headers()['authorization'] ?? ''));
    await api.postHandler(route, request);
  });
}
const created = async (route, request) => {
  const body = request.postDataJSON();
  const quote = { id: quotes.length + 1, ...body };
  quotes.push(quote);
  await route.fulfill({
    status: 201,
    contentType: 'application/json',
    headers: { location: `/api/quotes/${quote.id}` },
    body: JSON.stringify(quote),
  });
};
const failWith = (status, body) => async (route) =>
  route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify(body) });

// ---------- helpers ----------
async function axeScan(page, label) {
  // Let finite CSS animations finish: axe would otherwise read half-transparent colours mid-fade.
  await page.evaluate(() => Promise.all(document.getAnimations().filter((x) => x.effect?.getComputedTiming().iterations !== Infinity).map((x) => x.finished.catch(() => undefined))));
  await page.addScriptTag({ path: AXE_PATH });
  const r = await page.evaluate(async (tags) => {
    // eslint-disable-next-line no-undef
    const out = await axe.run(document, { runOnly: { type: 'tag', values: tags } });
    const pick = (items) =>
      items.map((v) => ({
        id: v.id,
        impact: v.impact,
        help: v.help,
        nodes: v.nodes.map((n) => ({
          target: n.target.join(' '),
          // Day 13 hero markup, not touched by this piece: reported separately, never hidden.
          inDay13Hero: Boolean(document.querySelector(n.target[0])?.closest('.hero')),
          summary: n.failureSummary,
        })),
      }));
    return {
      violations: pick(out.violations),
      incomplete: pick(out.incomplete),
      passes: out.passes.length,
      inapplicable: out.inapplicable.length,
    };
  }, AXE_TAGS);
  results.axe.push({ state: label, ...r });
  const hero = r.violations.filter((v) => v.nodes.every((n) => n.inDay13Hero));
  const own = r.violations.filter((v) => !hero.includes(v));
  check(`axe: ${label} - ${own.length} violations outside the Day 13 hero (${r.passes} rules passed, ${r.incomplete.length} need review)`, own.length === 0,
    own.map((v) => `${v.id}[${v.impact}] ${v.nodes.map((n) => n.target).join(';')}`).join(' | '));
  if (hero.length) console.log(`INFO  axe: ${label} - pre-existing Day 13 hero finding(s): ${hero.map((v) => v.id + '[' + v.impact + ']').join(', ')}`);
}

const active = (page) =>
  page.evaluate(() => {
    const a = document.activeElement;
    return {
      tag: a?.tagName.toLowerCase(),
      id: a?.id ?? '',
      type: a?.getAttribute('type'),
      label: a?.getAttribute('aria-label') ?? a?.textContent?.trim().slice(0, 30) ?? '',
      invalid: a?.getAttribute('aria-invalid'),
      expanded: a?.getAttribute('aria-expanded'),
      name: a?.getAttribute('formcontrolname'),
    };
  });
const describedText = (page, selector) =>
  page.evaluate((sel) => {
    const el = document.querySelector(sel);
    const ids = (el?.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
    return { ids, missing: ids.filter((id) => !document.getElementById(id)), text: ids.map((id) => document.getElementById(id)?.textContent?.trim()).join(' | ') };
  }, selector);
const statusText = (page) => page.locator('output.status').innerText();
const alertTexts = (page) => page.locator('[role="alert"]').allInnerTexts();
const shot = (page, name) => page.screenshot({ path: join(outDir, `${name}.png`), fullPage: false });

async function tabUntil(page, predicate, max = 30) {
  for (let i = 0; i < max; i++) {
    await page.keyboard.press('Tab');
    if (predicate(await active(page))) return i + 1;
  }
  return -1;
}
const isTrigger = (a) => a.tag === 'button' && a.expanded !== null && a.label.includes('Create Quote');

async function fillByKeyboard(page, locator, value) {
  await locator.focus();
  await page.keyboard.insertText(value);
}

// ---------- run ----------
const browser = await chromium.launch({ channel: 'chrome', headless: true });
try {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  const consoleErrors = [];
  page.on('console', (m) => m.type() === 'error' && consoleErrors.push(m.text()));
  page.on('pageerror', (e) => consoleErrors.push(String(e)));
  await installRoutes(page);
  api.postHandler = created;

  await page.goto(baseUrl);
  await page.waitForSelector('.card .author');
  await axeScan(page, '1 page loaded, form closed');
  await shot(page, '01-closed');

  // --- open with the keyboard ---
  await page.locator('#search').focus();
  const stops = await tabUntil(page, isTrigger);
  check('keyboard: Tab from the search box reaches the Create Quote button', stops > 0, `after ${stops} Tab(s)`);
  const trig = await active(page);
  check('trigger: aria-expanded is false while collapsed', trig.expanded === 'false');
  const hasControlsClosed = await page.evaluate(() => document.querySelector('app-quote-create button[aria-expanded]').hasAttribute('aria-controls'));
  check('trigger: no aria-controls while the panel is not rendered', !hasControlsClosed);
  await page.keyboard.press('Enter');
  await page.waitForSelector('form.form');
  let a = await active(page);
  check('Enter on the trigger opens the form and focuses Author', a.name === 'author', JSON.stringify(a));
  check('trigger: aria-expanded true and aria-controls resolves after opening', await page.evaluate(() => {
    const t = document.querySelector('app-quote-create button[aria-expanded]');
    return t.getAttribute('aria-expanded') === 'true' && !!document.getElementById(t.getAttribute('aria-controls'));
  }));
  await axeScan(page, '2 form open, empty, signed out');
  await shot(page, '02-open-empty');

  // --- focus visibility ---
  const focusStyle = await page.evaluate(() => {
    const s = getComputedStyle(document.activeElement);
    return { style: s.outlineStyle, width: parseFloat(s.outlineWidth), color: s.outlineColor };
  });
  check('focus indicator: focused Author has a visible outline (>= 2px, not none)', focusStyle.style !== 'none' && focusStyle.width >= 2, JSON.stringify(focusStyle));

  // --- Tab / Shift+Tab order ---
  const order = [];
  await page.locator('app-quote-create button[aria-expanded]').focus();
  for (let i = 0; i < 9; i++) {
    await page.keyboard.press('Tab');
    const x = await active(page);
    order.push(x.name ?? (x.tag === 'input' ? x.type : x.label));
  }
  check('Tab order: trigger > email > password > Sign in > author > text > Submit quote > Cancel',
    JSON.stringify(order.slice(0, 7)) === JSON.stringify(['email', 'password', 'Sign in', 'author', 'text', 'Submit quote', 'Cancel']),
    order.join(' > '));
  const back = [];
  await page.locator('form.form button', { hasText: 'Cancel' }).focus();
  for (let i = 0; i < 3; i++) {
    await page.keyboard.press('Shift+Tab');
    const x = await active(page);
    back.push(x.name ?? x.label);
  }
  check('Shift+Tab order from Cancel: Submit quote > text > author', JSON.stringify(back) === JSON.stringify(['Submit quote', 'text', 'author']), back.join(' > '));

  // --- invalid submit by Enter in the single-line field ---
  const before = api.posts.length;
  await page.locator('input[formcontrolname="author"]').focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector('.error');
  check('Enter in Author submits the form; invalid -> no POST sent', api.posts.length === before);
  a = await active(page);
  check('invalid submit: focus is on the first invalid field (Author), aria-invalid=true', a.name === 'author' && a.invalid === 'true', JSON.stringify(a));
  const d1 = await describedText(page, 'input[formcontrolname="author"]');
  check('invalid submit: aria-describedby resolves and includes the error text first', d1.missing.length === 0 && /Enter the author name/.test(d1.text) && /error$/.test(d1.ids[0]), d1.text);
  await axeScan(page, '3 invalid submit (both fields)');
  await shot(page, '03-invalid');

  // --- Enter in textarea inserts a newline ---
  const tx = page.locator('textarea');
  await tx.focus();
  await page.keyboard.type('line one');
  await page.keyboard.press('Enter');
  await page.keyboard.type('line two');
  check('Enter in the textarea inserts a newline and does not submit', (await tx.inputValue()) === 'line one\nline two' && api.posts.length === before);

  // --- text valid, author padded; server needs a sign-in first ---
  await page.locator('input[formcontrolname="author"]').fill('');
  await fillByKeyboard(page, page.locator('input[formcontrolname="author"]'), '  Kavin  ');
  await tx.fill('');
  await fillByKeyboard(page, tx, '  Small improvements lead to big results.  ');
  await page.locator('form.form button[type="submit"]').focus();
  await page.keyboard.press('Space');
  await page.waitForSelector('app-quote-create [role="alert"]');
  a = await active(page);
  check('signed out + valid draft: no POST, focus moves to the email field, draft kept',
    api.posts.length === before && a.type === 'email' && (await page.locator('input[formcontrolname="author"]').inputValue()) === '  Kavin  ');
  check('signed out: the sign-in prompt is an alert (announced once)', (await alertTexts(page)).filter((t) => /Sign in first/.test(t)).length === 1);

  // --- sign in by keyboard (mocked login) ---
  await page.keyboard.insertText('person@example.test');
  await page.keyboard.press('Tab');
  await page.keyboard.insertText('not-a-real-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector('.session');
  a = await active(page);
  check('sign-in by keyboard: signed in, status announced, focus on Author', a.name === 'author' && (await statusText(page)) === 'Signed in.', JSON.stringify(a));
  const leaked = await page.evaluate(() => JSON.stringify({ ...localStorage }) + JSON.stringify({ ...sessionStorage }) + document.cookie);
  check('token and password are not in localStorage, sessionStorage or cookies', !/fake-access-token|not-a-real-password/.test(leaked));

  // --- submitting + duplicate prevention + success ---
  let release;
  const gate = new Promise((r) => (release = r));
  api.postHandler = async (route, request) => {
    await gate;
    await created(route, request);
  };
  const getsBefore = api.gets;
  await page.locator('form.form button[type="submit"]').focus();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  await page.keyboard.press('Space');
  await page.waitForFunction(() => document.querySelector('output.status')?.textContent.includes('Creating'));
  check('submitting: status says "Creating quote…", button aria-disabled, inputs read-only',
    (await statusText(page)) === 'Creating quote…' &&
      (await page.locator('form.form button[type="submit"]').getAttribute('aria-disabled')) === 'true' &&
      (await page.locator('textarea').getAttribute('readonly')) !== null);
  await axeScan(page, '4 submitting');
  await shot(page, '04-submitting');
  release();
  await page.waitForFunction(() => document.querySelector('output.status')?.textContent === 'Quote created.');
  check('duplicate prevention: Enter, Enter, Space during the request sent exactly one POST', api.posts.length === before + 1, `posts=${api.posts.length - before}`);
  check('payload: exactly author and text, trimmed', JSON.stringify(api.posts.at(-1)) === JSON.stringify({ author: 'Kavin', text: 'Small improvements lead to big results.' }), JSON.stringify(api.posts.at(-1)));
  check('bearer header present on the POST (value never recorded)', api.authHeaderOnPost.at(-1) === true);
  a = await active(page);
  check('success: "Quote created." announced, form closed, focus returned to the trigger', isTrigger(a) && a.expanded === 'false', JSON.stringify(a));
  await page.waitForFunction((n) => document.querySelectorAll('.card .author').length >= n, quotes.length);
  check('success: list reloaded (GET issued) and shows the new quote exactly once',
    api.gets > getsBefore && (await page.locator('.card .author', { hasText: 'Kavin' }).count()) === 1);
  await axeScan(page, '5 after success');
  await shot(page, '05-success');

  // --- server validation 400 ---
  async function openAndFill(author, text) {
    await page.locator('app-quote-create button[aria-expanded]').focus();
    await page.keyboard.press('Enter');
    await page.waitForSelector('form.form');
    await page.locator('input[formcontrolname="author"]').fill('');
    await fillByKeyboard(page, page.locator('input[formcontrolname="author"]'), author);
    await page.locator('textarea').fill('');
    await fillByKeyboard(page, page.locator('textarea'), text);
  }
  const submitViaButton = async () => {
    await page.locator('form.form button[type="submit"]').focus();
    await page.keyboard.press('Enter');
  };
  api.postHandler = failWith(400, { errors: { author: ['Author is required.'], text: ['Text must be 1000 characters or fewer.'] } });
  await openAndFill('Server rejects me', 'Valid on the client');
  await submitViaButton();
  await page.waitForSelector('.error');
  a = await active(page);
  check('server 400: focus on the first affected field with its server message described', a.name === 'author' && a.invalid === 'true' && /Author is required/.test((await describedText(page, 'input[formcontrolname="author"]')).text));
  check('server 400: both messages shown, entered values preserved',
    (await page.locator('.error-line').allInnerTexts()).length === 2 && (await page.locator('input[formcontrolname="author"]').inputValue()) === 'Server rejects me');
  await axeScan(page, '6 server 400 field errors');
  await shot(page, '06-server-400');
  await page.locator('input[formcontrolname="author"]').focus();
  await page.keyboard.type('!');
  await page.waitForFunction(() => document.querySelectorAll('.error-line').length === 1, null, { timeout: 3000 }).catch(() => undefined);
  check('editing a field clears only its outdated server error', (await page.locator('.error-line').allInnerTexts()).length === 1);

  // --- 500, 403, network, 401 ---
  const scenario = async (name, handler, expectRe) => {
    api.postHandler = handler;
    const n = api.posts.length;
    await submitViaButton();
    await page.waitForFunction((src) => new RegExp(src).test(document.querySelector('app-quote-create [role="alert"]')?.textContent ?? ''), expectRe.source);
    const texts = await alertTexts(page);
    check(`${name}: one accessible alert, values kept, no auto-retry`, texts.some((t) => expectRe.test(t)) && api.posts.length === n + 1 && (await statusText(page)) === '', texts.join(' / ').slice(0, 110));
    await new Promise((r) => setTimeout(r, 400));
    check(`${name}: still exactly one POST after 400 ms (no automatic retry)`, api.posts.length === n + 1);
  };
  await page.locator('input[formcontrolname="author"]').fill('Still here');
  await page.locator('textarea').fill('Draft survives errors');
  await scenario('500', failWith(500, { title: 'Internal Server Error', detail: 'SQLite Error 5: locked' }), /ran into a problem/);
  check('500: backend detail is not shown', !(await page.locator('app-quote-create').innerText()).match(/sqlite|locked/i));
  await axeScan(page, '7 server error 500');
  await shot(page, '07-server-500');
  await scenario('503', failWith(503, { title: 'Service Unavailable' }), /temporarily unavailable/);
  await scenario('403', failWith(403, {}), /isn't allowed to create quotes/);
  api.postHandler = async (route) => route.abort('failed');
  {
    const n = api.posts.length;
    await submitViaButton();
    await page.waitForFunction(() => /Can't reach the Quotes API/.test(document.querySelector('[role="alert"]')?.textContent ?? ''));
    check('network failure: alert says the API cannot be reached; no auto-retry', api.posts.length === n + 1);
  }
  check('draft preserved through every failure', (await page.locator('textarea').inputValue()) === 'Draft survives errors');
  api.postHandler = failWith(401, {});
  await submitViaButton();
  await page.waitForFunction(() => /session has expired/.test(document.body.innerText));
  a = await active(page);
  check('401: "session has expired" alert, sign-in shown, focus on email, draft kept', a.type === 'email' && (await page.locator('textarea').inputValue()) === 'Draft survives errors');
  await axeScan(page, '8 session expired (sign-in shown with draft)');
  await shot(page, '08-session-expired');

  // --- sign in again and resubmit the preserved draft ---
  api.postHandler = created;
  await page.keyboard.insertText('person@example.test');
  await page.keyboard.press('Tab');
  await page.keyboard.insertText('not-a-real-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector('.session');
  const n2 = api.posts.length;
  await submitViaButton();
  await page.waitForFunction(() => document.querySelector('output.status')?.textContent === 'Quote created.');
  check('after re-sign-in the preserved draft is submitted once with a bearer token', api.posts.length === n2 + 1 && api.authHeaderOnPost.at(-1) === true);

  // --- sign-in failure, sign-out, cancel, Space on buttons ---
  await page.locator('app-quote-create button[aria-expanded]').focus();
  await page.keyboard.press('Space');
  await page.waitForSelector('form.form');
  check('Space on the trigger opens the form', (await active(page)).name === 'author');
  await page.locator('button.link').focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-sign-in-form');
  check('sign out by keyboard: sign-in shown, status "Signed out.", focus on email', (await statusText(page)) === 'Signed out.' && (await active(page)).type === 'email');
  api.loginStatus = 401;
  await page.keyboard.insertText('person@example.test');
  await page.keyboard.press('Tab');
  await page.keyboard.insertText('wrong');
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-sign-in-form [role="alert"]');
  a = await active(page);
  check('sign-in failure: one alert, password cleared and focused', a.type === 'password' && (await page.locator('input[type="password"]').inputValue()) === '' && (await page.locator('app-sign-in-form [role="alert"]').count()) === 1);
  await axeScan(page, '9 sign-in failed');
  api.loginStatus = 200;
  await page.locator('form.form button', { hasText: 'Cancel' }).focus();
  await page.keyboard.press('Space');
  await page.waitForFunction(() => !document.querySelector('form.form'));
  a = await active(page);
  check('Cancel by Space: form closed, focus returned to the Create Quote button', isTrigger(a));
  const escape = await tabUntil(page, (x) => x.tag === 'button' && x.label.startsWith('Open quote'));
  check('no keyboard trap: Tab moves on from the create button to the quote list', escape > 0, `after ${escape} Tab(s)`);

  // --- mobile reflow + reduced motion ---
  await page.setViewportSize({ width: 375, height: 812 });
  await page.locator('app-quote-create button[aria-expanded]').focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector('form.form');
  await page.keyboard.press('Enter'); // focus is on Author: submit empty
  await page.waitForSelector('.error');
  check('mobile 375px: no horizontal scrolling', await page.evaluate(() => document.documentElement.scrollWidth <= window.innerWidth), await page.evaluate(() => `${document.documentElement.scrollWidth} <= ${window.innerWidth}`));
  await axeScan(page, '10 mobile 375px, invalid');
  await shot(page, '10-mobile-invalid');

  // Chrome logs one 'Failed to load resource' line for every mocked 4xx/5xx reply; those are expected.
  const unexpected = consoleErrors.filter((e) => !/Failed to load resource/.test(e));
  results.summary.consoleErrors = consoleErrors;
  check('no unexpected console or page errors (mocked HTTP-error log lines excluded)', unexpected.length === 0, unexpected.join(' | ').slice(0, 200));
} finally {
  await browser.close();
}

const failed = results.checks.filter((c) => !c.pass);
results.summary.total = results.checks.length;
results.summary.failed = failed.length;
results.summary.axeStates = results.axe.length;
results.summary.axeViolations = results.axe.reduce((n, s) => n + s.violations.length, 0);
results.summary.axeViolationsOutsideDay13Hero = results.axe.reduce((n, s) => n + s.violations.filter((v) => !v.nodes.every((x) => x.inDay13Hero)).length, 0);
writeFileSync(join(outDir, 'results.json'), JSON.stringify(results, null, 2));
console.log(`\n${results.checks.length - failed.length}/${results.checks.length} checks passed; axe violations across ${results.axe.length} states: ${results.summary.axeViolations} total, ${results.summary.axeViolationsOutsideDay13Hero} outside the Day 13 hero`);
process.exit(failed.length ? 1 : 0);
