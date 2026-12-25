import lighthouse from 'lighthouse';
import * as chromeLauncher from 'chrome-launcher';
import fs from 'node:fs';

const url = process.argv[2];
const out = {};
for (const form of ['mobile', 'desktop']) {
  out[form] = [];
  for (let i = 1; i <= 3; i++) {
    const chrome = await chromeLauncher.launch({
      chromePath: 'C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe',
      chromeFlags: ['--headless=new', '--no-sandbox'],
    });
    const config = form === 'desktop' ? (await import('lighthouse/core/config/desktop-config.js')).default : undefined;
    const r = await lighthouse(url, { port: chrome.port, output: 'json', logLevel: 'error' }, config);
    await chrome.kill();
    const lhr = r.lhr;
    const row = {
      run: i,
      performance: Math.round(lhr.categories.performance.score * 100),
      accessibility: Math.round(lhr.categories.accessibility.score * 100),
      bestPractices: Math.round(lhr.categories['best-practices'].score * 100),
      seo: Math.round(lhr.categories.seo.score * 100),
      lcp: lhr.audits['largest-contentful-paint'].displayValue,
      cls: lhr.audits['cumulative-layout-shift'].displayValue,
      tbt: lhr.audits['total-blocking-time'].displayValue,
      fcp: lhr.audits['first-contentful-paint'].displayValue,
      failed: Object.values(lhr.audits).filter((a) => a.score !== null && a.score < 0.9 && a.scoreDisplayMode !== 'informative' && a.scoreDisplayMode !== 'notApplicable').map((a) => `${a.id}:${a.score}`),
    };
    out[form].push(row);
    console.log(form, JSON.stringify(row));
  }
}
fs.writeFileSync('results.json', JSON.stringify(out, null, 2));
