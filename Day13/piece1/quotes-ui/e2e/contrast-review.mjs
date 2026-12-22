// Day 14 Piece 1 review: resolves axe "needs review" colour-contrast items by sampling the REAL
// rendered pixels behind each text node (text made transparent), then computing the WCAG ratio
// against the computed text colour, worst case over all sampled pixels.
//   node e2e/contrast-review.mjs <baseUrl> <outFile>
import { chromium } from 'playwright-core';
import { createRequire } from 'node:module';
import { writeFileSync } from 'node:fs';
const require = createRequire(import.meta.url);
const AXE_PATH = require.resolve('axe-core/axe.min.js');
const [baseUrl, outFile] = process.argv.slice(2);
const lum = ([r, g, b]) => { const f = (c) => { c /= 255; return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4; }; return 0.2126 * f(r) + 0.7152 * f(g) + 0.0722 * f(b); };
const ratio = (a, b) => { const [x, y] = [lum(a), lum(b)].sort((p, q) => q - p); return (x + 0.05) / (y + 0.05); };

const quotes = [{ id: 1, author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.' }];
const browser = await chromium.launch({ channel: 'chrome', headless: true });
const out = [];
try {
  for (const vp of [{ w: 1280, h: 900 }, { w: 375, h: 812 }]) {
    const page = await (await browser.newContext({ viewport: { width: vp.w, height: vp.h } })).newPage();
    await page.route('**/api/quotes**', (r) => r.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(quotes) }));
    await page.goto(baseUrl);
    await page.waitForSelector('.card .author');
    for (const state of ['closed', 'open-invalid']) {
      if (state === 'open-invalid') {
        await page.locator('app-quote-create button[aria-expanded]').click();
        await page.waitForSelector('form.form');
        await page.keyboard.press('Enter');
        await page.waitForSelector('.error');
      }
      await page.evaluate(() => Promise.all(document.getAnimations().filter((x) => x.effect?.getComputedTiming().iterations !== Infinity).map((x) => x.finished.catch(() => undefined))));
      await page.addScriptTag({ path: AXE_PATH });
      const targets = await page.evaluate(async () => {
        const r = await axe.run(document, { runOnly: { type: 'rule', values: ['color-contrast'] } });
        return { violations: r.violations.length, incomplete: r.incomplete.flatMap((i) => i.nodes.map((n) => n.target.join(' '))) };
      });
      for (const sel of targets.incomplete) {
        const handle = await page.$(sel);
        if (!handle) continue;
        await handle.scrollIntoViewIfNeeded();
        const info = await handle.evaluate((el) => {
          const s = getComputedStyle(el);
          const r = el.getBoundingClientRect();
          return { color: s.color, size: s.fontSize, weight: s.fontWeight, rect: { x: r.x, y: r.y, width: r.width, height: r.height } };
        });
        const m = info.color.match(/[\d.]+/g).map(Number);
        const alpha = m[3] ?? 1;
        // Hide only the text of this element subtree and photograph what is behind it.
        const styleEl = await page.addStyleTag({ content: `${sel} , ${sel} * { color: transparent !important; text-shadow: none !important; }` });
        const clip = { x: Math.max(0, info.rect.x), y: Math.max(0, info.rect.y), width: Math.min(info.rect.width, vp.w - Math.max(0, info.rect.x)), height: Math.min(info.rect.height, vp.h - Math.max(0, info.rect.y)) };
        if (clip.width < 1 || clip.height < 1) { await styleEl.evaluate((n) => n.remove()); continue; }
        const png = await page.screenshot({ clip });
        await styleEl.evaluate((n) => n.remove());
        const px = await page.evaluate(async (b64) => {
          const img = new Image(); img.src = 'data:image/png;base64,' + b64; await img.decode();
          const c = document.createElement('canvas'); c.width = img.width; c.height = img.height;
          const g = c.getContext('2d'); g.drawImage(img, 0, 0);
          const d = g.getImageData(0, 0, c.width, c.height).data; const set = new Map();
          for (let i = 0; i < d.length; i += 4 * 7) set.set(d[i] + ',' + d[i + 1] + ',' + d[i + 2], [d[i], d[i + 1], d[i + 2]]);
          return [...set.values()];
        }, png.toString('base64'));
        let worst = Infinity;
        for (const bg of px) {
          const fg = [0, 1, 2].map((i) => Math.round(m[i] * alpha + bg[i] * (1 - alpha)));
          worst = Math.min(worst, ratio(fg, bg));
        }
        const px24 = parseFloat(info.size);
        const large = px24 >= 24 || (px24 >= 18.66 && Number(info.weight) >= 700);
        const need = large ? 3 : 4.5;
        out.push({ viewport: vp.w, state, target: sel, fontSize: info.size, need, worst: Number(worst.toFixed(2)), pass: worst >= need, distinctBackgroundColours: px.length });
      }
      out.push({ viewport: vp.w, state, summary: `axe color-contrast violations: ${targets.violations}, needs-review nodes: ${targets.incomplete.length}` });
    }
  }
} finally { await browser.close(); }
writeFileSync(outFile, JSON.stringify(out, null, 2));
const rows = out.filter((r) => r.target);
console.log(`${rows.filter((r) => r.pass).length}/${rows.length} reviewed nodes pass; failures:`);
for (const r of rows.filter((r) => !r.pass)) console.log(' ', r.viewport, r.state, r.target, `worst ${r.worst} < ${r.need}`);
for (const r of out.filter((r) => r.summary)) console.log(r.viewport, r.state, r.summary);
