// Day 14 Piece 1 review regressions (browser, mocked API, system Chrome).
//   node e2e/review-regressions.mjs <baseUrl> <outDir>
// Covers review items 1-5. Not part of `ng test`; not run in CI. Fake token, no real credential.
import { chromium } from 'playwright-core';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [baseUrl, outDir] = process.argv.slice(2);
if (!baseUrl || !outDir) {
  console.error('usage: node e2e/review-regressions.mjs <baseUrl> <outDir>');
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });

const results = [];
const check = (name, pass, detail = '') => {
  results.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`);
};

const api = { quotes: [], posts: [], postHandler: null, nextId: 1000 };
const seed = (n) => Array.from({ length: n }, (_, i) => ({ id: i + 1, author: `Author ${i + 1}`, text: `Text ${i + 1}` }));
const created = async (route, request) => {
  const body = request.postDataJSON();
  const quote = { id: api.nextId++, ...body };
  api.quotes.push(quote); // beyond page 1 when the list is already full
  await route.fulfill({ status: 201, contentType: 'application/json', headers: { location: `/api/quotes/${quote.id}` }, body: JSON.stringify(quote) });
};
const failWith = (status, body) => async (route) =>
  route.fulfill({ status, contentType: 'application/problem+json', body: JSON.stringify(body) });

async function installRoutes(page) {
  await page.route('**/api/auth/login', (route) =>
    route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify({ access_token: 'fake-access-token-for-browser-tests', refresh_token: 'ignored', expires_in: 900 }) }));
  await page.route('**/api/quotes**', async (route) => {
    const request = route.request();
    if (request.method() === 'GET') {
      return route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(api.quotes.slice(0, 20)) });
    }
    api.posts.push(request.postDataJSON());
    await api.postHandler(route, request);
  });
}

// Geometry: is the element fully below the sticky nav and inside the viewport?
const visibleBelowNav = (page, selector) =>
  page.evaluate((sel) => {
    const el = document.querySelector(sel);
    const nav = document.querySelector('.nav').getBoundingClientRect();
    const r = el.getBoundingClientRect();
    return { top: Math.round(r.top), bottom: Math.round(r.bottom), navBottom: Math.round(nav.bottom), vh: innerHeight, ok: r.top >= nav.bottom && r.bottom <= innerHeight };
  }, selector);

async function signInAndOpen(page) {
  await page.goto(baseUrl);
  await page.waitForSelector('.card .author');
  await page.locator('app-quote-create button[aria-expanded]').click();
  await page.waitForSelector('form.form');
  await page.locator('app-sign-in-form input[type="email"]').fill('person@example.test');
  await page.locator('app-sign-in-form input[type="password"]').fill('not-a-real-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector('.session');
}

const browser = await chromium.launch({ channel: 'chrome', headless: true });
try {
  // ---------- 1. sticky nav vs focused field (desktop and mobile) ----------
  for (const vp of [{ name: 'desktop', width: 1280, height: 700 }, { name: 'mobile', width: 375, height: 667 }]) {
    api.quotes = seed(25);
    const context = await browser.newContext({ viewport: { width: vp.width, height: vp.height } });
    const page = await context.newPage();
    await installRoutes(page);
    api.postHandler = created;
    await page.goto(baseUrl);
    await page.waitForSelector('.card .author');
    await page.locator('app-quote-create button[aria-expanded]').click();
    await page.waitForSelector('form.form');
    for (const field of ['author', 'text']) {
      // Scroll so the field's top edge is under the nav, then submit invalid from the submit button.
      const other = field === 'author' ? 'textarea' : 'input[formcontrolname="author"]';
      if (field === 'text') {
        await page.locator('input[formcontrolname="author"]').fill('Valid author');
      } else {
        await page.locator('input[formcontrolname="author"]').fill('');
      }
      await page.locator('textarea').fill('');
      await page.evaluate(() => window.scrollTo(0, document.documentElement.scrollHeight));
      await page.locator('form.form button[type="submit"]').focus();
      await page.evaluate((sel) => {
        const f = document.querySelector(sel).closest('.field');
        // Label and hint sit under the sticky nav while the control itself is inside the viewport:
        // the browser then sees the control as visible and does not scroll on focus.
        window.scrollBy(0, f.getBoundingClientRect().top - 10);
      }, field === 'author' ? 'input[formcontrolname="author"]' : 'textarea');
      await page.keyboard.press('Enter');
      await page.waitForSelector('.error');
      await page.waitForTimeout(400); // allow smooth/instant scroll to settle
      const sel = field === 'author' ? 'input[formcontrolname="author"]' : 'textarea';
      const geo = {};
      for (const part of ['label', '.hint', 'input, textarea', '.error', '.count']) {
        geo[part] = await page.evaluate(([s, p]) => {
          const f = document.querySelector(s).closest('.field');
          const el = p === 'input, textarea' ? f.querySelector(p) : f.querySelector(p);
          const nav = document.querySelector('.nav').getBoundingClientRect();
          const r = el.getBoundingClientRect();
          return { top: Math.round(r.top), bottom: Math.round(r.bottom), navBottom: Math.round(nav.bottom), ok: r.top >= nav.bottom && r.bottom <= innerHeight };
        }, [sel, part]);
      }
      const hidden = Object.entries(geo).filter(([, g]) => !g.ok).map(([k, g]) => `${k}(top ${g.top}, nav ${g.navBottom})`);
      check(`${vp.name} ${field}: label, hint, control, error and count are all below the sticky nav and in view after invalid submit`, hidden.length === 0, hidden.join('; '));
      if (field === 'author') await page.screenshot({ path: join(outDir, `geometry-${vp.name}-author.png`) });
    }
    await context.close();
  }

  // ---------- 2-5 on a desktop page with a full first page (25 quotes, page 1 shows 20) ----------
  api.quotes = seed(25);
  api.posts = [];
  const context = await browser.newContext({ viewport: { width: 1280, height: 900 } });
  const page = await context.newPage();
  await installRoutes(page);
  api.postHandler = created;
  const fillForm = async (author, text) => {
    await page.locator('input[formcontrolname="author"]').fill(author);
    await page.locator('textarea').fill(text);
  };
  const submit = () => page.locator('form.form button[type="submit"]').click();
  const status = () => page.locator('output.status').innerText();

  await signInAndOpen(page);

  // 2. distinct accessible names
  const names = await page.evaluate(() => ({
    opener: document.querySelector('app-quote-create button[aria-expanded]').innerText.trim(),
    submit: document.querySelector('form.form button[type="submit"]').innerText.trim(),
  }));
  check('item 2: opener and submit buttons have different accessible names', names.opener !== names.submit, JSON.stringify(names));
  check('item 2: getByRole finds exactly one button per name', (await page.getByRole('button', { name: 'Submit quote' }).count()) === 1 && (await page.getByRole('button', { name: 'Create Quote', exact: true }).count()) === 1);

  // 3. unchanged server-rejected field must not be re-sent; transient errors may be retried
  api.postHandler = failWith(400, { errors: { author: ['Author is not accepted.'] } });
  await fillForm('Rejected', 'Some text');
  let n = api.posts.length;
  await submit();
  await page.waitForSelector('.error');
  check('item 3: first submit sends one POST and shows the server message', api.posts.length === n + 1 && /not accepted/.test(await page.locator('.error').innerText()));
  await submit();
  await submit();
  await page.waitForTimeout(300);
  check('item 3: re-submitting the unchanged rejected value sends no further POST', api.posts.length === n + 1, `posts=${api.posts.length - n}`);
  check('item 3: focus returns to the rejected field', (await page.evaluate(() => document.activeElement.getAttribute('formcontrolname'))) === 'author');
  await page.locator('input[formcontrolname="author"]').fill('Rejected!');
  api.postHandler = failWith(503, { title: 'Service Unavailable' });
  await submit();
  await page.waitForSelector('app-quote-create .alert');
  await submit();
  await page.waitForTimeout(300);
  check('item 3: after editing, and for 503, the user can retry (2 more POSTs, user-initiated)', api.posts.length === n + 3, `posts=${api.posts.length - n}`);

  // 5. reauthentication keeps the draft and never resubmits automatically
  api.postHandler = failWith(401, {});
  n = api.posts.length;
  await fillForm('Draft author', 'Draft text kept across sign-in');
  await submit();
  await page.waitForSelector('app-sign-in-form');
  check('item 5: 401 shows sign-in and keeps the draft', (await page.locator('textarea').inputValue()) === 'Draft text kept across sign-in' && api.posts.length === n + 1);
  api.postHandler = created;
  await page.locator('app-sign-in-form input[type="email"]').fill('person@example.test');
  await page.locator('app-sign-in-form input[type="password"]').fill('not-a-real-password');
  await page.keyboard.press('Enter');
  await page.waitForSelector('.session');
  await page.waitForTimeout(600);
  check('item 5: after signing in again there is NO automatic POST and the draft is intact',
    api.posts.length === n + 1 && (await page.locator('input[formcontrolname="author"]').inputValue()) === 'Draft author' && (await page.locator('textarea').inputValue()) === 'Draft text kept across sign-in' && (await status()) === 'Signed in.',
    `posts=${api.posts.length - n}, status=${await status()}`);
  await submit();
  await page.waitForFunction(() => /Quote created/.test(document.querySelector('output.status')?.textContent ?? ''));
  check('item 5: the user-initiated submit then sends exactly one POST', api.posts.length === n + 2);

  // 4. created quote outside the displayed first 20 records is identified
  await page.waitForTimeout(400);
  const text = await status();
  check('item 4: success feedback identifies the new quote when it is not in the first 20', /number 10\d\d by Draft author/.test(text) && /first 20/.test(text), text);
  check('item 4: that quote is indeed not in the displayed list', (await page.locator('.card .author', { hasText: 'Draft author' }).count()) === 0);
  await page.screenshot({ path: join(outDir, 'success-outside-first-20.png') });
  // ...and a quote that IS displayed keeps the short message
  api.quotes = [];
  await page.locator('app-quote-create button[aria-expanded]').click();
  await fillForm('Visible author', 'Visible text');
  await submit();
  await page.waitForFunction(() => /Quote created/.test(document.querySelector('output.status')?.textContent ?? ''));
  await page.waitForTimeout(400);
  check('item 4: when the new quote is displayed the message stays short', (await status()) === 'Quote created.' && (await page.locator('.card .author', { hasText: 'Visible author' }).count()) === 1, await status());
  await context.close();
} finally {
  await browser.close();
}
const failed = results.filter((r) => !r.pass);
writeFileSync(join(outDir, 'results.json'), JSON.stringify({ total: results.length, failed: failed.length, checks: results }, null, 2));
console.log(`\n${results.length - failed.length}/${results.length} checks passed`);
process.exit(failed.length ? 1 : 0);
