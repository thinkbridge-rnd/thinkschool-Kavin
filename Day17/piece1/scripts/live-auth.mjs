import puppeteer from 'puppeteer-core';
import { execFileSync } from 'node:child_process';
import fs from 'node:fs';

// Credentials are read from the Container App secret into memory only; never printed or written.
const EMAIL = 'day17.test@example.com';
const PASSWORD = execFileSync('az', ['containerapp', 'secret', 'show', '-n', 'quotes-api', '-g', 'thinkschool-rg', '--secret-name', 'test-account-password', '--query', 'value', '-o', 'tsv'], { shell: true, encoding: 'utf8' }).trim();
const BFF = 'https://quotes-bff.gentleground-64c313f1.centralindia.azurecontainerapps.io';
const SWA = 'https://wonderful-meadow-0419ae200.4.azurestaticapps.net';
const outDir = process.argv[2];
const log = { api: {}, ui: {} };
const redact = (s) => String(s).split(PASSWORD).join('<redacted>');

// ---- API level through the BFF ----
const post = (path, body, token) => fetch(BFF + path, { method: 'POST', headers: { 'Content-Type': 'application/json', ...(token ? { Authorization: `Bearer ${token}` } : {}) }, body: JSON.stringify(body) });
let r = await post('/api/auth/login', { email: EMAIL, password: PASSWORD + 'x' });
log.api.loginWrongPassword = r.status;
r = await post('/api/auth/login', { email: EMAIL, password: PASSWORD });
log.api.loginValid = r.status;
const login = await r.json();
const token = login.access_token;
log.api.loginResponseFields = Object.keys(login);
log.api.createWithoutToken = (await post('/api/quotes', { author: 'x', text: 'y' })).status;
r = await post('/api/quotes', { author: 'Day17 Test', text: 'Day 17 live verification quote.' }, token);
log.api.createWithUserToken = r.status;
const created = await r.json();
log.api.createdFields = Object.keys(created);
const list = await (await fetch(BFF + '/api/quotes?page=1&size=20')).json();
log.api.listCount = list.length;
log.api.listContainsCreated = list.some((q) => q.id === created.id);
const detail = await fetch(BFF + `/api/quotes/${created.id}`);
log.api.detailStatus = detail.status;
log.api.invalidBody = (await post('/api/quotes', { author: '', text: '' }, token)).status;

// ---- UI level (real browser, real SWA + BFF) ----
const browser = await puppeteer.launch({ executablePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe', headless: true, args: ['--no-sandbox'] });
const page = await browser.newPage();
await page.setViewport({ width: 1280, height: 800 });
const errors = [];
page.on('pageerror', (e) => errors.push(redact(e.message)));
await page.goto(SWA + '/login', { waitUntil: 'networkidle0', timeout: 90000 });
await page.type('input[type="email"], input[formcontrolname="email"]', EMAIL);
await page.type('input[type="password"]', PASSWORD);
await Promise.all([page.waitForResponse((x) => x.url().includes('/api/auth/login'), { timeout: 60000 }), page.click('button[type="submit"]')]);
await page.waitForNetworkIdle({ idleTime: 800 });
log.ui.afterLoginPath = new URL(page.url()).pathname;
log.ui.navShowsSignOut = (await page.$$eval('nav button', (bs) => bs.map((b) => b.textContent.trim()))).includes('Sign out');
// create a quote through the real form, then open its detail through the list (in-app navigation keeps the in-memory session)
await page.click('app-quote-create button[aria-expanded]');
await page.waitForSelector('input[formcontrolname="author"]');
await page.type('input[formcontrolname="author"]', 'UI Tester');
await page.type('textarea[formcontrolname="text"]', 'Created through the live UI.');
await Promise.all([page.waitForResponse((x) => x.url().includes('/api/quotes') && x.request().method() === 'POST', { timeout: 60000 }).then((x) => { log.ui.createStatus = x.status(); }), page.click('form.form button[type="submit"]')]);
await page.waitForNetworkIdle({ idleTime: 800 });
log.ui.cardsAfterCreate = (await page.$$('.card-hit')).length;
await page.screenshot({ path: `${outDir}/live-signed-in-list.png` });
await page.click('.card-hit');
await page.waitForNetworkIdle({ idleTime: 800 });
log.ui.detailPath = new URL(page.url()).pathname;
await page.screenshot({ path: `${outDir}/live-detail.png` });
log.ui.pageErrors = errors.length;
await browser.close();

fs.writeFileSync(`${outDir}/live-auth-verification.json`, redact(JSON.stringify(log, null, 2)));
console.log(redact(JSON.stringify(log)));
