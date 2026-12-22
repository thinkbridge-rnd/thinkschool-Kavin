// Independent-review browser checks for Day 14 Piece 2. Not part of `ng test`, not run in CI.
//
//   node e2e/signal-forms-review.mjs <baseUrl> <outDir>
//
// Real Chrome, real keyboard events, API MOCKED at the network layer (fake token, no credentials).
// Reads the ACTUAL form state through Angular's dev-mode `ng.getComponent()`, so the numbers are
// field state, not screenshots. Needs the dev server (`ng serve`), because `ng` only exists there.
//   A. reset-after-success regression (Reactive and Signal)
//   B. Signal Forms field-state transition table
//   C. draft safety when switching versions, both directions
//   D. server 400 on Author: association, no re-send, correction; 500 and network retry
import { chromium } from 'playwright-core';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [baseUrl, outDir] = process.argv.slice(2);
if (!baseUrl || !outDir) {
  console.error('usage: node e2e/signal-forms-review.mjs <baseUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });
const results = { checks: [], stateTable: [], resetRegression: [] };
const check = (name, pass, detail = '') => {
  results.checks.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`);
};

// ---------- mocked API ----------
const api = { posts: [], mode: 'ok', gate: null, gets: 0 };
async function installRoutes(page) {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ access_token: 'fake-access-token-for-review', refresh_token: 'ignored', expires_in: 900 }) }));
  await page.route('**/api/quotes**', async (route) => {
    const request = route.request();
    if (request.method() === 'GET') {
      api.gets++;
      return route.fulfill({ status: 200, contentType: 'application/json', body: '[]' });
    }
    api.posts.push(request.postDataJSON());
    if (api.gate) await api.gate;
    switch (api.mode) {
      case '400author':
        return route.fulfill({ status: 400, contentType: 'application/problem+json', body: JSON.stringify({ errors: { author: ['That author name is not accepted.'] } }) });
      case '500':
        return route.fulfill({ status: 500, contentType: 'application/problem+json', body: '{}' });
      case 'network':
        return route.abort('failed');
      default:
        return route.fulfill({ status: 201, contentType: 'application/json', body: JSON.stringify({ id: api.posts.length, ...request.postDataJSON() }) });
    }
  });
}

// ---------- helpers ----------
const F = { reactive: 'app-quote-create', signal: 'app-quote-create-signal' };
const authorIn = (v) => `${F[v]} input[type="text"]`;
const textIn = (v) => `${F[v]} textarea`;
const trigger = (v) => `${F[v]} button[aria-expanded]`;
const radio = (v) => `input[name="form-version"][value="${v}"]`;
const wait = (page, ms = 300) => page.waitForTimeout(ms); // zoneless render frame
const active = (page) => page.evaluate(() => {
  const a = document.activeElement;
  return { tag: a?.tagName.toLowerCase(), id: a?.id ?? '', type: a?.getAttribute('type'), text: (a?.textContent ?? '').trim().slice(0, 30), invalid: a?.getAttribute('aria-invalid') };
});
const errors = (page, v) => page.locator(`${F[v]} .error`).evaluateAll((n) => n.map((e) => e.id.split('-').slice(-2).join('-') + ':' + e.textContent.trim().slice(0, 40)));
const forms = (page) => page.evaluate(() => ({ reactive: document.querySelectorAll('app-quote-create').length, signal: document.querySelectorAll('app-quote-create-signal').length }));
const checkedRadio = (page) => page.evaluate(() => document.querySelector('input[name="form-version"]:checked')?.value);

// Reads the real state from the component instance (dev mode only).
async function readState(page, v) {
  return page.evaluate((version) => {
    const tag = version === 'signal' ? 'app-quote-create-signal' : 'app-quote-create';
    const c = window.ng.getComponent(document.querySelector(tag));
    if (version === 'signal') {
      const f = c.quoteForm;
      const one = (x) => ({ value: x().value(), dirty: x().dirty(), notDirty: !x().dirty(), touched: x().touched(), invalid: x().invalid(), errors: x().errors().map((e) => e.kind) });
      return { author: one(f.author), text: one(f.text), form: { dirty: f().dirty(), touched: f().touched(), invalid: f().invalid(), submitting: f().submitting() } };
    }
    const g = c.form;
    const one = (x) => ({ value: x.value, dirty: x.dirty, notDirty: x.pristine, touched: x.touched, invalid: x.invalid, errors: Object.keys(x.errors ?? {}) });
    return { author: one(g.controls.author), text: one(g.controls.text), form: { dirty: g.dirty, touched: g.touched, invalid: g.invalid, submitting: c.submitting() } };
  }, v);
}

async function signIn(page, v) {
  await page.locator(`${F[v]} input[type="email"]`).fill('person@example.test');
  await page.locator(`${F[v]} input[type="password"]`).fill('not-a-real-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector(`${F[v]} .session`);
}
async function openForm(page, v) {
  await page.locator(trigger(v)).focus();
  await page.keyboard.press('Enter');
  await page.waitForSelector(authorIn(v));
  await wait(page);
}
async function newPage(browser) {
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  page.errors = [];
  page.on('pageerror', (e) => page.errors.push(String(e)));
  await installRoutes(page);
  api.posts.length = 0;
  api.mode = 'ok';
  api.gate = null;
  await page.goto(baseUrl);
  await page.waitForSelector(radio('reactive'));
  return { context, page };
}
async function selectVersion(page, to) {
  await page.locator(radio(to === 'signal' ? 'reactive' : 'signal')).focus();
  await page.keyboard.press(to === 'signal' ? 'ArrowRight' : 'ArrowLeft');
  await wait(page);
}

const browser = await chromium.launch({ channel: 'chrome', headless: true });
try {
  // =============== A. reset after success, Enter while Author has focus ===============
  for (const v of ['reactive', 'signal']) {
    const { context, page } = await newPage(browser);
    if (v === 'signal') await selectVersion(page, 'signal');
    await openForm(page, v);
    await signIn(page, v);
    await page.locator(authorIn(v)).focus();
    await page.keyboard.type('Kavin');
    await page.locator(textIn(v)).focus();
    await page.keyboard.type('Learning becomes meaningful through practice.');
    await page.locator(authorIn(v)).focus();
    await page.keyboard.press('Enter'); // submit with Author focused
    await page.waitForFunction((sel) => document.querySelector(sel)?.textContent.includes('Quote created'), `${F[v]} output.status`);
    await wait(page);
    const closedFocus = await active(page);
    await page.keyboard.press('Enter'); // reopen from the trigger
    await page.waitForSelector(authorIn(v));
    await wait(page, 500);
    const st = await readState(page, v);
    const shown = await errors(page, v);
    const focus = await active(page);
    const rec = {
      version: v, posts: api.posts.length, closedFocusIsTrigger: closedFocus.text.includes('Create Quote'),
      authorValue: st.author.value, textValue: st.text.value,
      author: { dirty: st.author.dirty, touched: st.author.touched }, text: { dirty: st.text.dirty, touched: st.text.touched },
      visibleErrors: shown, ariaInvalid: focus.invalid, focusOnAuthor: focus.type === 'text',
    };
    results.resetRegression.push(rec);
    check(`A ${v}: Enter in Author submits once; after the 201 focus is on the trigger`, rec.posts === 1 && rec.closedFocusIsTrigger, JSON.stringify({ posts: rec.posts, focus: closedFocus.text }));
    check(`A ${v}: reopened form has blank values, dirty=false, touched=false`, rec.authorValue === '' && rec.textValue === '' && !rec.author.dirty && !rec.author.touched && !rec.text.dirty && !rec.text.touched, JSON.stringify(rec));
    check(`A ${v}: reopened form shows no premature error, aria-invalid=false, focus on Author`, rec.visibleErrors.length === 0 && rec.ariaInvalid === 'false' && rec.focusOnAuthor, JSON.stringify({ errors: rec.visibleErrors, invalid: rec.ariaInvalid }));
    await context.close();
  }

  // =============== B. Signal Forms field-state transition table ===============
  {
    const { context, page } = await newPage(browser);
    await selectVersion(page, 'signal');
    const v = 'signal';
    const row = async (step, how) => {
      const st = await readState(page, v);
      results.stateTable.push({ step, how, author: st.author, text: st.text, form: st.form, visibleErrors: await errors(page, v) });
      return st;
    };
    let st = await row('1 fresh form (component created, panel collapsed)', 'no interaction');
    check('B1 fresh: pristine, untouched on both fields and the form', !st.author.dirty && !st.author.touched && !st.text.dirty && !st.text.touched && !st.form.dirty && !st.form.touched);

    await openForm(page, v);
    st = await row('2 opened; Author focused, not edited', 'Enter on Create Quote (focus moves to Author)');
    check('B2 focus without editing: dirty=false, touched=false', !st.author.dirty && !st.author.touched && (await errors(page, v)).length === 0);

    // Click the card heading instead of Tab: Tab would move focus INTO Text and a later move out of it
    // would touch Text, which is a different transition from the one this row measures.
    await page.locator(`${F[v]} h2`).click();
    await wait(page);
    st = await row('3 blur Author without editing', 'click the card heading (focus leaves Author, goes nowhere)');
    check('B3 blur without editing: Author touched=true, dirty=false, invalid=true (required); Text untouched', st.author.touched && !st.author.dirty && st.author.invalid && !st.text.touched && !st.text.dirty);

    await page.locator(authorIn(v)).focus();
    await page.keyboard.type('Kavin');
    await wait(page);
    st = await row('4 type valid text in Author', 'keyboard.type("Kavin")');
    check('B4 typing: Author dirty=true, !dirty=false, invalid=false; touched stays true from step 3', st.author.dirty && !st.author.notDirty && !st.author.invalid && st.author.touched);

    await page.keyboard.press('Tab');
    await wait(page);
    st = await row('5 blur Author after editing', 'Tab out of Author (focus lands in Text)');
    check('B5 blur after editing: Author dirty=true, touched=true, invalid=false; Text still untouched', st.author.dirty && st.author.touched && !st.author.invalid && !st.text.touched && !st.text.dirty);

    await page.locator(authorIn(v)).focus();
    await page.keyboard.press('Control+A');
    await page.keyboard.press('Delete');
    await wait(page);
    st = await row('6 clear the previously entered Author text', 'select all + Delete');
    check('B6 cleared: value empty, Author STAYS dirty=true (dirty does not revert), invalid=true, error shown', st.author.value === '' && st.author.dirty && st.author.invalid && (await errors(page, v)).some((e) => e.startsWith('author-error')));

    await page.keyboard.press('Enter');
    await wait(page, 500);
    st = await row('7 invalid submission (both fields empty)', 'Enter in Author');
    check('B7 invalid submit: no POST, both fields touched and invalid, whole form touched+invalid, focus on Author', api.posts.length === 0 && st.author.touched && st.text.touched && st.author.invalid && st.text.invalid && st.form.touched && st.form.invalid && (await active(page)).type === 'text');

    await signIn(page, v);
    await page.locator(authorIn(v)).focus();
    await page.keyboard.type('Kavin');
    await page.locator(textIn(v)).focus();
    await page.keyboard.type('Persistent text.');
    api.mode = '500';
    await page.locator(authorIn(v)).focus();
    await page.keyboard.press('Enter');
    await page.waitForSelector(`${F[v]} [role="alert"]`);
    await wait(page);
    st = await row('8 failed submission (500), draft kept', 'Enter in Author, mocked 500');
    check('B8 failed submit: values kept, both dirty+touched, valid again (a 500 is not a field error), submitting=false', st.author.value === 'Kavin' && st.author.dirty && st.text.dirty && st.author.touched && !st.author.invalid && !st.form.invalid && !st.form.submitting);

    api.mode = 'ok';
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => document.querySelector('app-quote-create-signal output.status')?.textContent.includes('Quote created'));
    await wait(page);
    await page.keyboard.press('Enter');
    await page.waitForSelector(authorIn(v));
    await wait(page, 500);
    st = await row('9 successful submit, reset, reopened', 'Enter in Author (201), then Enter on trigger');
    check('B9 success + reopen: blank, every field and the form dirty=false touched=false, no errors', st.author.value === '' && st.text.value === '' && !st.author.dirty && !st.author.touched && !st.text.dirty && !st.text.touched && !st.form.dirty && !st.form.touched && (await errors(page, v)).length === 0);

    await page.keyboard.type('Half');
    await page.keyboard.press('Tab');
    await page.locator(`${F[v]} form button`, { hasText: 'Cancel' }).click();
    await wait(page);
    await openForm(page, v);
    await wait(page, 500);
    st = await row('10 cancel (after typing + blur), reopened', 'type, Tab, click Cancel, reopen');
    check('B10 cancel + reopen: blank, dirty=false, touched=false, no errors, focus on Author', st.author.value === '' && !st.author.dirty && !st.author.touched && !st.text.touched && !st.form.dirty && (await errors(page, v)).length === 0 && (await active(page)).type === 'text');
    check('B whole form vs field: form.dirty/touched are true as soon as one field is (step 4 and 5 rows)', results.stateTable[3].form.dirty && results.stateTable[4].form.touched);
    await context.close();
  }

  // =============== C. draft safety when switching, both directions ===============
  for (const [from, to] of [['reactive', 'signal'], ['signal', 'reactive']]) {
    const tag = `C ${from}->${to}`;
    const { context, page } = await newPage(browser);
    if (from === 'signal') await selectVersion(page, 'signal');
    await openForm(page, from);
    await signIn(page, from);
    await page.locator(authorIn(from)).focus();
    await page.keyboard.type('Draft A');

    await selectVersion(page, to);
    let fm = await forms(page);
    let a = await active(page);
    check(`${tag}: arrow key with a draft asks first; only the ${from} form exists; radio still ${from}; focus on "Keep editing"`, (await page.locator('.confirm').count()) === 1 && fm[from] === 1 && fm[to] === 0 && (await checkedRadio(page)) === from && a.text === 'Keep editing', JSON.stringify({ fm, radio: await checkedRadio(page), focus: a.text }));
    await page.keyboard.press('Enter'); // Keep editing
    await wait(page);
    a = await active(page);
    check(`${tag}: Keep editing keeps the draft, closes the prompt, focus returns to the ${from} radio`, (await page.locator(authorIn(from)).inputValue()) === 'Draft A' && (await page.locator('.confirm').count()) === 0 && a.type === 'radio' && (await checkedRadio(page)) === from);

    // collapsed form that contains a draft
    await page.locator(trigger(from)).click();
    await wait(page);
    check(`${tag}: collapsing keeps the draft (form hidden)`, (await page.locator(authorIn(from)).count()) === 0 && (await readState(page, from).catch(() => null)) !== null);
    await selectVersion(page, to);
    check(`${tag}: a COLLAPSED form with a draft still asks before switching`, (await page.locator('.confirm').count()) === 1 && (await forms(page))[to] === 0);
    await page.keyboard.press('Enter');
    await wait(page);
    await page.locator(trigger(from)).click();
    await wait(page);
    check(`${tag}: reopening after Keep editing shows the draft`, (await page.locator(authorIn(from)).inputValue()) === 'Draft A');

    // failed submission containing a draft
    api.mode = '500';
    await page.locator(textIn(from)).focus();
    await page.keyboard.type('Failed text');
    await page.locator(authorIn(from)).focus();
    await page.keyboard.press('Enter');
    await page.waitForSelector(`${F[from]} [role="alert"]`);
    await wait(page);
    await selectVersion(page, to);
    check(`${tag}: after a failed submit the draft still blocks an unconfirmed switch`, (await page.locator('.confirm').count()) === 1 && (await forms(page))[to] === 0 && (await page.locator(authorIn(from)).inputValue()) === 'Draft A');
    await page.keyboard.press('Enter');
    await wait(page);

    // active submission
    api.mode = 'ok';
    let release;
    api.gate = new Promise((r) => (release = r));
    const n = api.posts.length;
    await page.locator(authorIn(from)).focus();
    await page.keyboard.press('Enter');
    await page.waitForFunction((sel) => document.querySelector(sel)?.textContent.includes('Creating'), `${F[from]} output.status`);
    const blocked = await page.evaluate(() => ({ disabled: document.querySelector('fieldset.versions').matches(':disabled'), help: document.querySelector('.help').textContent }));
    await page.locator(radio(to)).click({ force: true, timeout: 1500 }).catch(() => undefined);
    await wait(page);
    fm = await forms(page);
    check(`${tag}: active submission locks the selector, a forced click changes nothing, one POST`, blocked.disabled && /unavailable/.test(blocked.help) && fm[from] === 1 && fm[to] === 0 && (await checkedRadio(page)) === from && api.posts.length === n + 1, JSON.stringify({ ...blocked, fm }));
    release();
    api.gate = null;
    await page.waitForFunction((sel) => document.querySelector(sel)?.textContent.includes('Quote created'), `${F[from]} output.status`);
    await wait(page);
    check(`${tag}: after the 201 the selector is enabled again`, !(await page.evaluate(() => document.querySelector('fieldset.versions').matches(':disabled'))));

    // discard path, stale errors, return trip
    await openForm(page, from);
    await page.keyboard.type('Another draft');
    await page.keyboard.press('Tab');
    await page.keyboard.press('Tab'); // blur Text untouched -> show an error on the old form
    await wait(page);
    const staleBefore = (await errors(page, from)).length;
    await selectVersion(page, to);
    await page.keyboard.press('Tab');
    await page.keyboard.press('Enter'); // Discard and switch
    await wait(page);
    fm = await forms(page);
    check(`${tag}: Discard and switch leaves exactly one form (${to}) and the radio matches`, fm[to] === 1 && fm[from] === 0 && (await checkedRadio(page)) === to && (await page.locator('.confirm').count()) === 0, JSON.stringify(fm));
    await openForm(page, to);
    check(`${tag}: the new form is empty with no stale errors (old form had ${staleBefore})`, (await page.locator(authorIn(to)).inputValue()) === '' && (await errors(page, to)).length === 0);
    await page.locator(`${F[to]} form button`, { hasText: 'Cancel' }).click();
    await selectVersion(page, from);
    await openForm(page, from);
    check(`${tag}: switching back (no draft, no prompt) gives a fresh ${from} form`, (await page.locator('.confirm').count()) === 0 && (await page.locator(authorIn(from)).inputValue()) === '' && (await errors(page, from)).length === 0 && (await checkedRadio(page)) === from);
    check(`${tag}: no page errors`, page.errors.length === 0, page.errors.join(' | '));
    await context.close();
  }

  // =============== D. server validation (Signal Forms) ===============
  {
    const { context, page } = await newPage(browser);
    const v = 'signal';
    await selectVersion(page, v);
    await openForm(page, v);
    await signIn(page, v);
    await page.locator(authorIn(v)).focus();
    await page.keyboard.type('Rejected Author');
    await page.locator(textIn(v)).focus();
    await page.keyboard.type('Original text');
    api.mode = '400author';
    await page.locator(authorIn(v)).focus();
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => document.querySelector('app-quote-create-signal [id$="-author-error"]'));
    await wait(page);
    check('D 400: one POST, server message on Author, focus Author, aria-invalid=true', api.posts.length === 1 && /not accepted/.test((await errors(page, v)).join()) && (await active(page)).invalid === 'true');

    await page.keyboard.press('Enter');
    await wait(page, 500);
    check('D resubmitting the unchanged values sends nothing and keeps the error', api.posts.length === 1 && (await errors(page, v)).some((e) => e.startsWith('author-error')) && (await active(page)).type === 'text');

    await page.locator(textIn(v)).focus();
    await page.keyboard.press('End');
    await page.keyboard.type(' more');
    await wait(page);
    const idRel = await page.evaluate(() => {
      const a = document.querySelector('app-quote-create-signal input[type="text"]');
      const ids = a.getAttribute('aria-describedby').split(/\s+/);
      return { ids, errorFirst: /author-error$/.test(ids[0]), text: document.getElementById(ids[0])?.textContent.trim(), invalid: a.getAttribute('aria-invalid') };
    });
    let st = await readState(page, v);
    check('D editing only Quote Text: the Author error remains, correctly associated (describedby, aria-invalid), Author still invalid', idRel.errorFirst && /not accepted/.test(idRel.text) && idRel.invalid === 'true' && st.author.invalid && st.author.errors.includes('server') && !st.text.invalid, JSON.stringify({ ...idRel, authorErrors: st.author.errors }));

    await page.locator(authorIn(v)).focus();
    await page.keyboard.press('Enter');
    await wait(page, 500);
    check('D submitting after the Text edit does NOT re-send the rejected Author', api.posts.length === 1 && (await active(page)).type === 'text');

    await page.keyboard.press('Control+A');
    await page.keyboard.type('Accepted Author');
    await wait(page);
    check('D correcting Author clears its server error', (await errors(page, v)).length === 0);
    api.mode = 'ok';
    await page.keyboard.press('Enter');
    await page.waitForFunction(() => document.querySelector('app-quote-create-signal output.status')?.textContent.includes('Quote created'));
    check('D corrected submission succeeds with exactly {author,text}', api.posts.length === 2 && JSON.stringify(api.posts[1]) === JSON.stringify({ author: 'Accepted Author', text: 'Original more'.replace('Original', 'Original text') }), JSON.stringify(api.posts[1]));

    for (const mode of ['500', 'network']) {
      await wait(page);
      await openForm(page, v);
      await page.keyboard.type('Retry Author');
      await page.locator(textIn(v)).focus();
      await page.keyboard.type('Retry text');
      const before = api.posts.length;
      api.mode = mode;
      await page.locator(authorIn(v)).focus();
      await page.keyboard.press('Enter');
      await page.waitForSelector(`${F[v]} [role="alert"]`);
      await wait(page, 600);
      const kept = (await page.locator(authorIn(v)).inputValue()) === 'Retry Author' && (await page.locator(textIn(v)).inputValue()) === 'Retry text';
      check(`D ${mode}: exactly one POST (no automatic retry), alert shown, draft kept`, api.posts.length === before + 1 && kept);
      api.mode = 'ok';
      await page.keyboard.press('Enter');
      await page.waitForFunction(() => document.querySelector('app-quote-create-signal output.status')?.textContent.includes('Quote created'));
      check(`D ${mode}: an intentional retry with the same values is allowed and succeeds`, api.posts.length === before + 2 && JSON.stringify(api.posts.at(-1)) === JSON.stringify({ author: 'Retry Author', text: 'Retry text' }));
    }
    await context.close();
  }

  // =============== E. selector and discard prompt at 375px ===============
  {
    const { context, page } = await newPage(browser);
    await page.setViewportSize({ width: 375, height: 800 });
    await selectVersion(page, 'signal');
    await openForm(page, 'signal');
    await page.keyboard.type('Half typed');
    await selectVersion(page, 'reactive');
    await page.locator('.confirm').scrollIntoViewIfNeeded();
    await page.locator('section.switch').scrollIntoViewIfNeeded();
    await wait(page);
    await page.screenshot({ path: join(outDir, 'mobile-selector-confirm.png') });
    const m = await page.evaluate(() => ({
      overflow: document.documentElement.scrollWidth - document.documentElement.clientWidth,
      choices: [...document.querySelectorAll('label.choice')].map((l) => Math.round(l.getBoundingClientRect().height)),
      buttons: [...document.querySelectorAll('.confirm .btn')].map((b) => Math.round(b.getBoundingClientRect().height)),
    }));
    check('E mobile 375px: no horizontal scroll; option labels and prompt buttons are at least 24px tall (WCAG 2.2 target size)', m.overflow <= 0 && [...m.choices, ...m.buttons].every((h) => h >= 24), JSON.stringify(m));
    await context.close();
  }
} finally {
  await browser.close();
}
const failed = results.checks.filter((c) => !c.pass);
writeFileSync(join(outDir, 'results.json'), JSON.stringify({ ...results, summary: { checks: results.checks.length, failed: failed.length } }, null, 2));
console.log(`\n${results.checks.length - failed.length}/${results.checks.length} checks passed`);
process.exit(failed.length ? 1 : 0);
