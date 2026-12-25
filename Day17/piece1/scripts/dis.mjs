import puppeteer from 'puppeteer-core';
const BFF = 'quotes-bff.gentleground';
const b = await puppeteer.launch({ executablePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe', headless: true, args: ['--no-sandbox'] });
const p = await b.newPage();
await p.setViewport({ width: 1280, height: 800 });
await p.goto('https://wonderful-meadow-0419ae200.4.azurestaticapps.net/quotes', { waitUntil: 'networkidle0', timeout: 90000 });
let calls = 0;
await p.setRequestInterception(true);
p.on('request', (r) => {
  if (r.url().includes(BFF)) { calls++; setTimeout(() => r.continue().catch(() => {}), 2000); } else r.continue();
});
const sel = 'button[aria-label="Refresh quotes"]';
await p.evaluate((s) => { const x = document.querySelector(s); x.click(); x.click(); }, sel);
await new Promise((r) => setTimeout(r, 500));
const during = await p.$eval(sel, (x) => ({ disabled: x.disabled, spinning: x.classList.contains('spinning') }));
await p.click(sel).catch(() => {}); // clicking a disabled button does nothing
await new Promise((r) => setTimeout(r, 2500));
const after = await p.$eval(sel, (x) => ({ disabled: x.disabled, spinning: x.classList.contains('spinning') }));
console.log(JSON.stringify({ requestsForTwoSyncClicksPlusOneDisabledClick: calls, during, after }));
await b.close();
