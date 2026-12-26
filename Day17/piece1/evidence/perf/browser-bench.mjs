// Real Chrome against the live SWA + BFF. Usage: node browser-bench.mjs <label> <runs> [coldFirst]
// Measures: /quotes list visible, sign-in click -> signed-in (nav shows Sign out), then list reload.
import puppeteer from 'puppeteer-core';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';
const [label, runs = '3'] = process.argv.slice(2);
const SWA = 'https://wonderful-meadow-0419ae200.4.azurestaticapps.net';
const PW = execFileSync('az', ['containerapp', 'secret', 'show', '-n', 'quotes-api', '-g', 'thinkschool-rg', '--secret-name', 'test-account-password', '--query', 'value', '-o', 'tsv'], { shell: true }).toString().trim();
const browser = await puppeteer.launch({ executablePath: 'C:/Program Files/Google/Chrome/Application/chrome.exe', headless: true, args: ['--no-sandbox'] });
const out = [];
for (let i = 1; i <= Number(runs); i++) {
  const ctx = await browser.createBrowserContext(); const page = await ctx.newPage();
  const row = { label, run: i, at: new Date().toISOString() };
  let t = performance.now();
  await page.goto(SWA + '/quotes', { waitUntil: 'domcontentloaded', timeout: 120000 });
  await page.waitForFunction(() => { const m = document.querySelector('main')?.innerText ?? ''; return m && !m.includes('Loading quotes'); }, { timeout: 120000 });
  row.listVisibleMs = Math.round(performance.now() - t);
  await page.goto(SWA + '/login', { waitUntil: 'networkidle0', timeout: 120000 });
  await page.type('input[type="email"], input[formcontrolname="email"]', 'day17.test@example.com');
  await page.type('input[type="password"]', PW);
  t = performance.now();
  await page.click('button[type="submit"]');
  await page.waitForFunction(() => [...document.querySelectorAll('nav button')].some((b) => b.textContent.trim() === 'Sign out'), { timeout: 120000 });
  row.signInMs = Math.round(performance.now() - t);
  t = performance.now();
  await page.goto(SWA + '/quotes', { waitUntil: 'domcontentloaded' });
  await page.waitForFunction(() => { const m = document.querySelector('main')?.innerText ?? ''; return m && !m.includes('Loading quotes'); }, { timeout: 120000 });
  row.listReloadMs = Math.round(performance.now() - t);
  out.push(row); console.log(JSON.stringify(row)); await ctx.close();
}
fs.appendFileSync(new URL(`./browser-${label}.jsonl`, import.meta.url), out.map((r) => JSON.stringify(r)).join('\n') + '\n');
await browser.close();
