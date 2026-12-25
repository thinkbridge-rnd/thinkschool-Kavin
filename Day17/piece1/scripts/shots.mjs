import puppeteer from 'puppeteer-core';
import fs from 'node:fs';

const outDir = process.argv[2];
fs.mkdirSync(outDir, { recursive: true });
const PAGE_URL = 'https://wonderful-meadow-0419ae200.4.azurestaticapps.net/quotes';
const BFF = 'quotes-bff.gentleground-64c313f1.centralindia.azurecontainerapps.io';
const browser = await puppeteer.launch({
  executablePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
  headless: true,
  args: ['--no-sandbox'],
});
const log = {};

for (const [name, vp] of [
  ['desktop', { width: 1280, height: 800 }],
  ['mobile', { width: 390, height: 844, isMobile: true, deviceScaleFactor: 2 }],
]) {
  const page = await browser.newPage();
  await page.setViewport(vp);
  const calls = [];
  const failures = [];
  page.on('request', (r) => { if (r.url().includes(BFF)) calls.push(`${r.method()} ${new URL(r.url()).pathname}${new URL(r.url()).search}`); });
  page.on('requestfailed', (r) => failures.push(r.url()));
  const navCount = { n: 0 };
  page.on('framenavigated', (f) => { if (f === page.mainFrame()) navCount.n++; });
  await page.goto(PAGE_URL, { waitUntil: 'networkidle0', timeout: 90000 });
  await page.waitForSelector('button[aria-label="Refresh quotes"]');
  const info = await page.evaluate(() => {
    const b = document.querySelector('button[aria-label="Refresh quotes"]');
    const r = b.getBoundingClientRect();
    const nav = document.querySelector('nav[aria-label="Main"]').getBoundingClientRect();
    return {
      inHero: !!document.querySelector('.hero button'),
      title: b.title,
      aria: b.getAttribute('aria-label'),
      box: [Math.round(r.x), Math.round(r.y), Math.round(r.width), Math.round(r.height)],
      navRightEdge: Math.round(nav.right),
      hScroll: document.documentElement.scrollWidth > window.innerWidth,
      empty: document.body.innerText.includes('No quotes') || document.querySelector('.state') !== null,
    };
  });
  await page.screenshot({ path: `${outDir}/${name}-list.png` });
  const before = calls.length;
  const navBefore = navCount.n;
  await page.evaluate(() => { const b = document.querySelector('button[aria-label="Refresh quotes"]'); b.click(); b.click(); });
  await new Promise((r) => setTimeout(r, 15));
  const disabledDuring = await page.$eval('button[aria-label="Refresh quotes"]', (b) => b.disabled);
  await page.screenshot({ path: `${outDir}/${name}-refreshing.png` });
  await page.waitForNetworkIdle({ idleTime: 600 });
  const afterEnabled = await page.$eval('button[aria-label="Refresh quotes"]', (b) => !b.disabled);
  log[name] = {
    ...info,
    requestsAfterClicks: calls.slice(before),
    disabledDuringRefresh: disabledDuring,
    enabledAfter: afterEnabled,
    fullPageReload: navCount.n !== navBefore,
    failedRequests: failures.length,
  };
  // Button must be absent off the list route
  await page.goto(PAGE_URL + '/1', { waitUntil: 'networkidle0', timeout: 90000 });
  log[name].buttonOnDetailRoute = !!(await page.$('button[aria-label="Refresh quotes"]'));
  await page.close();
}

// Error state: BFF requests aborted by the browser (simulated outage; label as simulated).
{
  const page = await browser.newPage();
  await page.setViewport({ width: 1280, height: 800 });
  await page.setRequestInterception(true);
  page.on('request', (r) => (r.url().includes(BFF) ? r.abort() : r.continue()));
  await page.goto(PAGE_URL, { waitUntil: 'domcontentloaded', timeout: 90000 });
  await page.waitForFunction(() => !document.querySelector('main').innerText.includes('Loading quotes'), { timeout: 60000 });
  await page.screenshot({ path: `${outDir}/desktop-error-state.png` });
  log.errorState = { text: (await page.$eval('main', (m) => m.innerText)).slice(0, 400) };
  await page.close();
}
// Loading state: BFF responses delayed 3s (real network otherwise).
{
  const page = await browser.newPage();
  await page.setViewport({ width: 1280, height: 800 });
  await page.setRequestInterception(true);
  page.on('request', (r) => { if (r.url().includes(BFF)) setTimeout(() => r.continue().catch(() => {}), 3000); else r.continue(); });
  await page.goto(PAGE_URL, { waitUntil: 'domcontentloaded', timeout: 90000 });
  await page.waitForFunction(() => document.querySelector('main').innerText.includes('Loading quotes'), { timeout: 20000 });
  await page.screenshot({ path: `${outDir}/desktop-loading-state.png` });
  log.loadingState = { shown: true };
  await page.close();
}
await browser.close();
fs.writeFileSync(`${outDir}/browser-verification.json`, JSON.stringify(log, null, 2));
console.log(JSON.stringify(log, null, 2));
