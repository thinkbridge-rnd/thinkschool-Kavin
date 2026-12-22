// Browser verification for Day 14 Piece 2 (Signal Forms preview). Not part of `ng test`, not run in CI.
//
//   node e2e/signal-forms-browser.mjs <baseUrl> <outDir>
//
// Drives the real Angular dev build in the system Chrome with REAL keyboard events (Playwright
// dispatches trusted key presses) and runs axe-core at each UI state. The Quotes API is MOCKED at
// the browser network layer (page.route): this proves UI behaviour and accessibility rules only,
// not the real API contract (see the real-backend run) and it is not a screen-reader test.
// The access token is a fake placeholder; no real credential is used or printed.
import { chromium } from 'playwright-core';
import { createRequire } from 'node:module';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const require = createRequire(import.meta.url);
const AXE_PATH = require.resolve('axe-core/axe.min.js');
const [baseUrl, outDir] = process.argv.slice(2);
if (!baseUrl || !outDir) {
  console.error('usage: node e2e/signal-forms-browser.mjs <baseUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });

const AXE_TAGS = ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'];
const results = { axe: [], checks: [] };
const check = (name, pass, detail = '') => {
  results.checks.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`);
};

// ---------- mocked API ----------
const quotes = [{ id: 1, author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.' }];
const api = { posts: [], gets: 0, postHandler: null };
async function installRoutes(page) {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ access_token: 'fake-access-token-for-browser-tests', refresh_token: 'ignored', expires_in: 900 }),
    }),
  );
  await page.route('**/api/quotes**', async (route) => {
    const request = route.request();
    if (request.method() === 'GET') {
      api.gets++;
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(quotes) });
    }
    api.posts.push(request.postDataJSON());
    await api.postHandler(route, request);
  });
}
const created = async (route, request) => {
  const quote = { id: quotes.length + 1, ...request.postDataJSON() };
  quotes.push(quote);
  await route.fulfill({ status: 201, contentType: 'application/json', body: JSON.stringify(quote) });
};
const failWith = (status, body) => (route) =>
  route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify(body) });

// ---------- helpers ----------
async function axeScan(page, label) {
  await page.evaluate(() => Promise.all(document.getAnimations().filter((x) => x.effect?.getComputedTiming().iterations !== Infinity).map((x) => x.finished.catch(() => undefined))));
  await page.addScriptTag({ path: AXE_PATH });
  const r = await page.evaluate(async (tags) => {
    // eslint-disable-next-line no-undef
    const out = await axe.run(document, { runOnly: { type: 'tag', values: tags } });
    const pick = (items) => items.map((v) => ({
      id: v.id, impact: v.impact, help: v.help,
      nodes: v.nodes.map((n) => ({ target: n.target.join(' '), inDay13Hero: Boolean(document.querySelector(n.target[0])?.closest('.hero')) })),
    }));
    return { violations: pick(out.violations), incomplete: pick(out.incomplete), passes: out.passes.length };
  }, AXE_TAGS);
  results.axe.push({ state: label, ...r });
  const hero = r.violations.filter((v) => v.nodes.every((n) => n.inDay13Hero));
  const own = r.violations.filter((v) => !hero.includes(v));
  check(`axe: ${label} - ${own.length} violations outside the Day 13 hero (${r.passes} rules passed, ${r.incomplete.length} need review)`, own.length === 0,
    own.map((v) => `${v.id}[${v.impact}] ${v.nodes.map((n) => n.target).join(';')}`).join(' | '));
  if (hero.length) console.log(`INFO  axe: ${label} - pre-existing Day 13 hero finding(s): ${hero.map((v) => v.id + '[' + v.impact + ']').join(', ')}`);
}
const active = (page) => page.evaluate(() => {
  const a = document.activeElement;
  return { tag: a?.tagName.toLowerCase(), id: a?.id ?? '', type: a?.getAttribute('type'), label: (a?.getAttribute('aria-label') ?? a?.textContent ?? '').trim().slice(0, 30), invalid: a?.getAttribute('aria-invalid'), value: a?.getAttribute('value') };
});
const described = (page, selector) => page.evaluate((sel) => {
  const el = document.querySelector(sel);
  const ids = (el?.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);
  return { ids, missing: ids.filter((id) => !document.getElementById(id)), text: ids.map((id) => document.getElementById(id)?.textContent?.trim()).join(' | ') };
}, selector);
// Zoneless change detection renders a frame after the last event, so absence checks wait for it.
const gone = (page, selector) => page.waitForSelector(selector, { state: 'detached', timeout: 2000 }).then(() => true, () => false);
const shot = (page, name) => page.screenshot({ path: join(outDir, `${name}.png`) });
const authorSel = 'app-quote-create-signal input[type="text"]';
const textSel = 'app-quote-create-signal textarea';
const stateOf = (page) => page.evaluate(() => ({
  reactive: !!document.querySelector('app-quote-create'),
  signal: !!document.querySelector('app-quote-create-signal'),
  checked: document.querySelector('input[name="form-version"]:checked')?.value,
}));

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
  let s = await stateOf(page);
  check('default: only the Reactive Forms form is rendered, Reactive option checked', s.reactive && !s.signal && s.checked === 'reactive', JSON.stringify(s));
  await axeScan(page, '1 default (Reactive Forms) with the version selector');
  await shot(page, '01-default-reactive');

  // --- select the version with the keyboard (native radio group: arrow keys) ---
  await page.locator('input[name="form-version"][value="reactive"]').focus();
  await page.keyboard.press('ArrowRight');
  await page.waitForSelector('app-quote-create-signal');
  s = await stateOf(page);
  check('keyboard: ArrowRight on the radio group switches to Signal Forms (only that form rendered)', s.signal && !s.reactive && s.checked === 'signal', JSON.stringify(s));
  check('switch announced in the status region', /Signal Forms \(preview\)/.test(await page.locator('output.version-status').innerText()));
  check('focus stays on the checked radio after switching', (await active(page)).type === 'radio');

  // --- open the Signal form with the keyboard ---
  await page.keyboard.press('Tab');
  const trig = await active(page);
  check('Tab from the radio group reaches the Create Quote button', trig.label.includes('Create Quote'), JSON.stringify(trig));
  await page.keyboard.press('Enter');
  await page.waitForSelector(`${authorSel}`);
  let a = await active(page);
  check('Enter opens the Signal form and focuses Author', a.id.endsWith('-author'), JSON.stringify(a));
  check('pristine: no error is shown just from opening/focusing', (await page.locator('app-quote-create-signal .error').count()) === 0);
  await axeScan(page, '2 Signal form open, empty, signed out');
  await shot(page, '02-signal-open-empty');

  const focusStyle = await page.evaluate(() => { const st = getComputedStyle(document.activeElement); return { style: st.outlineStyle, width: parseFloat(st.outlineWidth) }; });
  check('focus indicator: focused Author has a visible outline (>= 2px)', focusStyle.style !== 'none' && focusStyle.width >= 2, JSON.stringify(focusStyle));

  // --- real blur => touched => required error (no typing needed) ---
  await page.keyboard.press('Tab');
  await page.waitForSelector('app-quote-create-signal .error');
  const d0 = await described(page, authorSel);
  check('real blur on empty Author: required error appears, linked via aria-describedby (error first)', d0.missing.length === 0 && /Enter the author name/.test(d0.text) && /error$/.test(d0.ids[0]), d0.text);
  check('Author reports aria-invalid=true, the untouched Text field shows nothing', (await page.locator(authorSel).getAttribute('aria-invalid')) === 'true' && (await page.locator('app-quote-create-signal .error').count()) === 1);

  // --- typing clears the error immediately ---
  await page.locator(authorSel).focus();
  await page.keyboard.type('  Kavin  ');
  check('typing a real value clears the Author error', (await gone(page, '[id$="-author-error"]')));
  check('counter shows the trimmed length', /5 of 200 characters/.test(await page.locator('app-quote-create-signal .count').first().innerText()));

  // --- invalid submit by Enter: text missing ---
  const before = api.posts.length;
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => document.activeElement?.tagName === 'TEXTAREA');
  a = await active(page);
  check('Enter in Author submits; Text empty -> no POST, focus on the first invalid field (Text)', api.posts.length === before && a.tag === 'textarea' && a.invalid === 'true', JSON.stringify(a));
  await axeScan(page, '3 Signal form invalid submit');
  await shot(page, '03-signal-invalid');

  // --- Enter in the textarea is a newline ---
  await page.keyboard.type('line one');
  await page.keyboard.press('Enter');
  await page.keyboard.type('line two');
  check('Enter in the textarea inserts a newline and does not submit', (await page.locator(textSel).inputValue()) === 'line one\nline two' && api.posts.length === before);

  // --- signed out + valid: sign-in first ---
  await page.locator('app-quote-create-signal form.form button[type="submit"]').focus();
  await page.keyboard.press('Space');
  await page.waitForSelector('app-quote-create-signal [role="alert"]');
  a = await active(page);
  check('signed out + valid draft: no POST, focus moves to the email field, draft kept', api.posts.length === before && a.type === 'email' && (await page.locator(authorSel).inputValue()) === '  Kavin  ');

  // --- sign in (mocked) by keyboard ---
  await page.keyboard.insertText('person@example.test');
  await page.keyboard.press('Tab');
  await page.keyboard.insertText('not-a-real-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-quote-create-signal .session');
  a = await active(page);
  check('signed in: focus moves to Author, draft still there', a.id.endsWith('-author') && (await page.locator(authorSel).inputValue()) === '  Kavin  ');

  // --- 400: server field errors, focus, correction ---
  api.postHandler = failWith(400, { type: 'x', title: 'One or more validation errors occurred.', status: 400, errors: { author: ['Author name is not allowed.'] } });
  await page.locator('app-quote-create-signal form.form button[type="submit"]').focus();
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => document.querySelector('app-quote-create-signal .error')?.textContent.includes('not allowed'));
  a = await active(page);
  const d1 = await described(page, authorSel);
  check('400: server message shown on Author, focused, aria-invalid, describedby resolves', a.id.endsWith('-author') && a.invalid === 'true' && d1.missing.length === 0 && /not allowed/.test(d1.text), JSON.stringify(a));
  check('400: draft kept', (await page.locator(textSel).inputValue()) === 'line one\nline two');
  const postsAfter400 = api.posts.length;
  await page.keyboard.press('Enter');
  await page.waitForTimeout(150);
  check('400: submitting the same rejected value again sends nothing', api.posts.length === postsAfter400);
  await axeScan(page, '4 Signal form after server 400');
  await shot(page, '04-signal-server-400');
  await page.keyboard.type('x');
  check('400: editing the field clears its server error', await gone(page, '[id$="-author-error"]'));

  // --- 503: draft kept, retry intentional ---
  api.postHandler = failWith(503, { title: 'unavailable' });
  const n503 = api.posts.length;
  await page.keyboard.press('Enter');
  await page.waitForSelector('app-quote-create-signal [role="alert"]');
  await page.waitForTimeout(300);
  check('503: exactly one POST (no automatic retry), alert shown, draft kept', api.posts.length === n503 + 1 && (await page.locator(textSel).inputValue()) === 'line one\nline two');

  // --- success, with an in-flight gate: duplicate prevention + switch blocked ---
  let release;
  const gate = new Promise((r) => (release = r));
  api.postHandler = async (route, request) => { await gate; await created(route, request); };
  const n = api.posts.length;
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => document.querySelector('app-quote-create-signal output.status')?.textContent.includes('Creating'));
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  const inflight = await page.evaluate(() => ({
    readonly: document.querySelector('app-quote-create-signal input[type="text"]').readOnly,
    busy: document.querySelector('app-quote-create-signal form').getAttribute('aria-busy'),
    radiosDisabled: [...document.querySelectorAll('input[name="form-version"]')].every((r) => r.matches(':disabled')),
    label: document.querySelector('app-quote-create-signal button[type="submit"]').textContent.trim(),
  }));
  check('in flight: exactly one POST despite repeated Enter; fields read-only; aria-busy; button says Creating…', api.posts.length === n + 1 && inflight.readonly && inflight.busy === 'true' && inflight.label === 'Creating…', JSON.stringify(inflight));
  check('in flight: the form-version radios are disabled (unsafe switching blocked)', inflight.radiosDisabled);
  await shot(page, '05-signal-submitting');
  release();
  await page.waitForFunction(() => document.querySelector('app-quote-create-signal output.status')?.textContent.includes('Quote created'));
  a = await active(page);
  check('success: payload is exactly {author,text}, trimmed', JSON.stringify(api.posts.at(-1)) === JSON.stringify({ author: 'Kavin  x', text: 'line one\nline two' }), JSON.stringify(api.posts.at(-1)));
  check('success: form closed, focus returns to the Create Quote button, list reloaded', a.label.includes('Create Quote') && api.gets >= 2, `gets=${api.gets}`);
  await shot(page, '06-signal-success');
  await page.keyboard.press('Enter');
  await page.waitForSelector(authorSel);
  await page.waitForTimeout(300);
  const reopened = { author: await page.locator(authorSel).inputValue(), text: await page.locator(textSel).inputValue(), errors: await page.locator('app-quote-create-signal .error').count(), errorIds: await page.locator('app-quote-create-signal .error').evaluateAll((n) => n.map((e) => e.id.split('-').slice(-2).join('-'))), focus: (await active(page)).id };
  check('reopen after success: fields empty, pristine, no errors', reopened.author === '' && reopened.text === '' && reopened.errors === 0, JSON.stringify(reopened));

  // --- draft safety when switching ---
  await page.keyboard.type('Half typed');
  await page.locator('input[name="form-version"][value="signal"]').focus();
  await page.keyboard.press('ArrowLeft');
  await page.waitForSelector('.confirm');
  a = await active(page);
  s = await stateOf(page);
  check('draft: switching asks first, nothing changes yet, focus on "Keep editing"', s.signal && !s.reactive && s.checked === 'signal' && a.label === 'Keep editing', JSON.stringify({ ...s, focus: a.label }));
  await axeScan(page, '7 discard confirmation visible');
  await shot(page, '07-switch-confirm');
  await page.keyboard.press('Enter');
  await page.waitForFunction(() => !document.querySelector('.confirm'));
  check('draft: Keep editing keeps the text and the form, returns focus to the radio', (await page.locator(authorSel).inputValue()) === 'Half typed' && (await active(page)).type === 'radio');
  await page.keyboard.press('ArrowLeft');
  await page.waitForSelector('.confirm');
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter'); // "Discard and switch"
  await page.waitForSelector('app-quote-create');
  s = await stateOf(page);
  check('draft: Discard and switch shows only the Reactive form', s.reactive && !s.signal && s.checked === 'reactive', JSON.stringify(s));

  // --- mobile ---
  await page.setViewportSize({ width: 375, height: 800 });
  await page.locator('input[name="form-version"][value="reactive"]').focus();
  await page.keyboard.press('ArrowRight');
  await page.waitForSelector('app-quote-create-signal');
  await page.locator('app-quote-create-signal button[aria-expanded]').click();
  await page.locator('app-quote-create-signal form.form button[type="submit"]').click();
  await page.waitForSelector('app-quote-create-signal .error');
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  check('mobile 375px: no horizontal scrolling with the selector and invalid Signal form', overflow <= 0, `overflow=${overflow}px`);
  await axeScan(page, '8 mobile Signal form invalid');
  await shot(page, '08-mobile-signal-invalid');

  // The mocked 400 and 503 responses make Chrome log "Failed to load resource"; those are expected.
  const unexpected = consoleErrors.filter((e) => !/Failed to load resource: the server responded with a status of (400|503)/.test(e));
  check('no unexpected console errors or page errors during the run', unexpected.length === 0, unexpected.join(' | ').slice(0, 300));
  await context.close();
} finally {
  await browser.close();
}
const failed = results.checks.filter((c) => !c.pass);
writeFileSync(join(outDir, 'results.json'), JSON.stringify({ ...results, summary: { checks: results.checks.length, failed: failed.length } }, null, 2));
console.log(`\n${results.checks.length - failed.length}/${results.checks.length} checks passed`);
process.exit(failed.length ? 1 : 0);
