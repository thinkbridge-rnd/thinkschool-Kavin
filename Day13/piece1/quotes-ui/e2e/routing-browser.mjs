// AUTOMATED browser verification for Day 16 Piece 1 (not part of `ng test`, not run in CI).
// This is NOT the human manual verification: that stays PENDING in Day16/piece1/MANUAL-TESTING.md.
//
//   E2E_EMAIL=... E2E_PASSWORD=... node e2e/routing-browser.mjs <uiUrl> <outDir>
//
// Drives the real Angular dev build in the system Chrome against a REAL, isolated Quotes API (the
// dev server's proxy decides which one). It checks routing, the guard, lazy chunk timing, the
// return URL, view transitions and axe-core on each page. The account is a throwaway created by the
// person running it; credentials and tokens stay in memory and are never printed or written.
import { chromium } from 'playwright-core';
import { createRequire } from 'node:module';
import { mkdirSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const require = createRequire(import.meta.url);
const AXE_PATH = require.resolve('axe-core/axe.min.js');
const [uiUrl, outDir] = process.argv.slice(2);
const { E2E_EMAIL: email, E2E_PASSWORD: password } = process.env;
if (!uiUrl || !outDir || !email || !password) {
  console.error(
    'usage: E2E_EMAIL=.. E2E_PASSWORD=.. node e2e/routing-browser.mjs <uiUrl> <outDir>',
  );
  process.exit(2);
}
mkdirSync(outDir, { recursive: true });

const results = { checks: [], axe: [] };
const check = (name, pass, detail = '') => {
  results.checks.push({ name, pass: Boolean(pass), detail });
  console.log(`${pass ? 'PASS' : 'FAIL'}  ${name}${detail ? '  -> ' + detail : ''}`);
};

const browser = await chromium.launch({ channel: 'chrome', headless: true });

// Records every network request and every document.startViewTransition() call with its outcome.
async function newPage(reducedMotion) {
  const context = await browser.newContext({
    viewport: { width: 1280, height: 900 },
    reducedMotion: reducedMotion ? 'reduce' : 'no-preference',
  });
  const page = await context.newPage();
  const net = [];
  page.on('request', (r) =>
    net.push({ method: r.method(), url: new URL(r.url()).pathname + new URL(r.url()).search }),
  );
  await page.addInitScript(() => {
    window.__vt = [];
    if (!document.startViewTransition) return;
    const original = document.startViewTransition.bind(document);
    document.startViewTransition = (arg) => {
      const entry = { ready: 'pending', skipped: false };
      window.__vt.push(entry);
      const t = original(arg);
      t.ready.then(
        () => (entry.ready = 'ready'),
        () => ((entry.ready = 'rejected'), (entry.skipped = true)),
      );
      return t;
    };
  });
  return { context, page, net };
}

async function axe(page, name) {
  await page.addScriptTag({ path: AXE_PATH });
  const r = await page.evaluate(() =>
    window.axe.run(document, {
      runOnly: ['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa', 'best-practice'],
    }),
  );
  const violations = r.violations.map((v) => ({
    id: v.id,
    impact: v.impact,
    nodes: v.nodes.length,
  }));
  results.axe.push({ page: name, violations: violations.length, details: violations });
  check(
    `axe: ${name} has no violations`,
    violations.length === 0,
    violations.map((v) => `${v.id}(${v.impact})`).join(', '),
  );
}

const path = (page) => new URL(page.url()).pathname + new URL(page.url()).search;
const detailCalls = (net) => net.filter((n) => /^\/api\/quotes\/[^/?]+$/.test(n.url));
const settle = (page) => page.waitForLoadState('networkidle');
// networkidle can fire before a lazy route has issued its XHR, so assert only once the UI shows the result.
const waitFor = (page, selector, text) =>
  page
    .locator(selector, text ? { hasText: text } : {})
    .first()
    .waitFor({ timeout: 10000 });
const vtSettled = (page, count) =>
  page.waitForFunction(
    (n) => window.__vt.length >= n && window.__vt.at(-1).ready !== 'pending',
    count,
    { timeout: 10000 },
  );

try {
  // ---- 1. anonymous deep link to the protected route ----
  {
    const { context, page, net } = await newPage(false);
    await page.goto(`${uiUrl}/quotes/1`);
    await settle(page);
    check(
      'anonymous /quotes/1 redirects to login with returnUrl',
      path(page) === '/login?returnUrl=%2Fquotes%2F1',
      path(page),
    );
    check(
      'anonymous /quotes/1 made zero detail API calls',
      detailCalls(net).length === 0,
      JSON.stringify(detailCalls(net)),
    );
    check(
      'login page shows the sign-in notice',
      (await page.locator('.notice').innerText()).includes('Sign in to view this page'),
    );
    await axe(page, 'login');

    // ---- 2. unauthenticated list is public ----
    await page.goto(`${uiUrl}/quotes`);
    await settle(page);
    check('anonymous /quotes shows cards', (await page.locator('.card .author').count()) >= 2);
    check(
      'cards are links to /quotes/:id',
      (await page.locator('a.card-hit').first().getAttribute('href')) === '/quotes/1',
    );
    await axe(page, 'quotes list');

    // ---- 3. sign in from the guard redirect, return to the requested quote ----
    await page.goto(`${uiUrl}/quotes/1`);
    await settle(page);
    await page.fill('input[type="email"]', email);
    await page.fill('input[type="password"]', password);
    await page.click('button[type="submit"]');
    await page.waitForURL('**/quotes/1');
    await waitFor(page, '.detail-id', 'Quote #1');
    check('after login the user returns to /quotes/1', path(page) === '/quotes/1', path(page));
    check(
      'detail API called exactly once for id 1',
      detailCalls(net).filter((n) => n.url === '/api/quotes/1').length === 1,
      JSON.stringify(detailCalls(net)),
    );
    check('detail shows the quote', (await page.locator('.detail-id').innerText()) === 'Quote #1');
    check(
      'Back from the detail page skips the login entry (replaceUrl)',
      await (async () => {
        await page.goBack();
        await settle(page);
        return !path(page).startsWith('/login');
      })(),
      path(page),
    );
    await page.goto(`${uiUrl}/quotes`); // fresh document: token is in memory only
    await settle(page);

    // ---- 4. a refresh signs out (token is memory-only) ----
    await page.goto(`${uiUrl}/quotes/2`);
    await settle(page);
    check(
      'page refresh loses the in-memory token and returns to login',
      path(page) === '/login?returnUrl=%2Fquotes%2F2',
      path(page),
    );
    await context.close();
  }

  // ---- 5. signed-in navigation, view transitions, states ----
  {
    const { context, page, net } = await newPage(false);
    await page.goto(`${uiUrl}/quotes`);
    await settle(page);
    await page.click('nav a[href^="/login"]');
    await page.fill('input[type="email"]', email);
    await page.fill('input[type="password"]', password);
    await page.click('button[type="submit"]');
    await page.waitForURL('**/quotes');
    await settle(page);
    const supported = await page.evaluate(() => typeof document.startViewTransition === 'function');
    check('Chrome supports the View Transitions API', supported);

    await page.fill('#search', 'two');
    await page.click('a.card-hit'); // the only match: quote 2
    await page.waitForURL('**/quotes/2');
    await waitFor(page, '.detail-id', 'Quote #2');
    await vtSettled(page, 1);
    check('card click opens /quotes/2', path(page) === '/quotes/2');
    check(
      'detail API called for id 2',
      detailCalls(net).some((n) => n.url === '/api/quotes/2'),
    );
    let vt = await page.evaluate(() => window.__vt);
    check(
      'list -> detail ran a view transition that became ready',
      vt.length >= 1 && vt.at(-1).ready === 'ready',
      JSON.stringify(vt),
    );
    check(
      'shared element name matches on the detail card',
      (await page.locator('.detail').evaluate((e) => getComputedStyle(e).viewTransitionName)) ===
        'quote-2',
    );
    check(
      'main landmark received focus after navigation',
      await page.evaluate(() => document.activeElement?.id === 'main-content'),
    );
    await axe(page, 'quote detail');

    await page.goBack();
    await waitFor(page, '.card .author');
    await vtSettled(page, 2);
    check('Back returns to /quotes', path(page) === '/quotes');
    check('search term kept after Back', (await page.inputValue('#search')) === 'two');
    check(
      'no loading skeleton after Back (cached list shown at once)',
      (await page.locator('.skeleton').count()) === 0,
    );
    vt = await page.evaluate(() => window.__vt);
    check(
      'detail -> list (Back) ran a view transition that became ready',
      vt.length >= 2 && vt.at(-1).ready === 'ready',
      JSON.stringify(vt),
    );

    await page.goto(`${uiUrl}/quotes`); // reset to a clean document, then sign in again for the next checks
    await settle(page);
    await page.click('nav a[href^="/login"]');
    await page.fill('input[type="email"]', email);
    await page.fill('input[type="password"]', password);
    await page.click('button[type="submit"]');
    await page.waitForURL('**/quotes');
    await settle(page);

    // invalid, missing, unknown (client-side navigation keeps the token)
    const go = async (to, selector, text) => {
      await page.evaluate((u) => {
        history.pushState({}, '', u);
        window.dispatchEvent(new PopStateEvent('popstate'));
      }, to);
      await waitFor(page, selector, text);
    };
    const callsBefore = detailCalls(net).length;
    for (const bad of ['abc', '0', '-1', '2147483648', '1.5']) {
      await go(`/quotes/${bad}`, '[role="alert"] h1', "isn't a valid quote link");
      check(
        `/quotes/${bad} shows the invalid-link state`,
        (await page.locator('[role="alert"] h1').innerText()).includes("isn't a valid quote link"),
      );
    }
    check(
      'invalid ids made zero detail API calls',
      detailCalls(net).length === callsBefore,
      `${detailCalls(net).length - callsBefore} extra`,
    );
    await go('/quotes/999999', '[role="alert"] h1', 'Quote not found');
    check(
      '/quotes/999999 called the exact detail endpoint once',
      detailCalls(net).filter((n) => n.url === '/api/quotes/999999').length === 1,
    );
    check(
      '/quotes/999999 shows the Quote not found state (real 404)',
      (await page.locator('[role="alert"] h1').innerText()) === 'Quote not found',
    );
    await axe(page, 'quote not found');
    await go('/definitely/not/a/page', 'h1', 'Page not found');
    check(
      'unknown route shows the friendly not-found page',
      (await page.locator('h1').innerText()) === 'Page not found',
    );
    await axe(page, 'page not found');
    await go('/quotes/1', '.detail-id', 'Quote #1');
    await go('/quotes/2', '.detail-id', 'Quote #2');
    check(
      'param change /quotes/1 -> /quotes/2 shows quote #2',
      (await page.locator('.detail-id').innerText()) === 'Quote #2',
    );
    await page.screenshot({ path: join(outDir, 'automated-detail-desktop.png') });
    await context.close();
  }

  // ---- 6. reduced motion: no view transition animation ----
  {
    const { context, page } = await newPage(true);
    await page.goto(`${uiUrl}/quotes`);
    await settle(page);
    await page.click('nav a[href^="/login"]');
    await page.fill('input[type="email"]', email);
    await page.fill('input[type="password"]', password);
    await page.click('button[type="submit"]');
    await page.waitForURL('**/quotes');
    await settle(page);
    await page.click('a.card-hit >> nth=0');
    await page.waitForURL(/\/quotes\/\d+$/);
    await waitFor(page, '.detail-id');
    await vtSettled(page, 1);
    const vt = await page.evaluate(() => window.__vt);
    check(
      'prefers-reduced-motion: the transition is skipped (ready rejected)',
      vt.length >= 1 && vt.at(-1).skipped === true,
      JSON.stringify(vt),
    );
    check('prefers-reduced-motion: navigation still completed', /\/quotes\/\d+$/.test(path(page)));
    await context.close();
  }

  // ---- 7. browser without View Transitions: plain navigation ----
  {
    const { context, page } = await newPage(false);
    // newPage() already installed a counting wrapper as an own property; remove it and the real one.
    await page.addInitScript(() => {
      delete document.startViewTransition;
      delete Document.prototype.startViewTransition;
    });
    await page.goto(`${uiUrl}/quotes`);
    await settle(page);
    await page.click('nav a[href^="/login"]');
    await page.fill('input[type="email"]', email);
    await page.fill('input[type="password"]', password);
    await page.click('button[type="submit"]');
    await page.waitForURL('**/quotes');
    await settle(page);
    check(
      'fallback: API removed from the page',
      await page.evaluate(() => typeof document.startViewTransition === 'undefined'),
    );
    await page.click('a.card-hit >> nth=0');
    await page.waitForURL(/\/quotes\/\d+$/);
    await settle(page);
    await waitFor(page, '.detail-id');
    check(
      'fallback: navigation works without startViewTransition',
      (await page.locator('.detail-id').count()) === 1,
    );
    await context.close();
  }
} finally {
  await browser.close();
}

const failed = results.checks.filter((c) => !c.pass);
results.summary = {
  total: results.checks.length,
  passed: results.checks.length - failed.length,
  failed: failed.length,
};
writeFileSync(
  join(outDir, 'routing-browser-results.json'),
  JSON.stringify(results, null, 2) + '\n',
);
console.log(`\n${results.summary.passed}/${results.summary.total} checks passed`);
process.exit(failed.length === 0 ? 0 : 1);
