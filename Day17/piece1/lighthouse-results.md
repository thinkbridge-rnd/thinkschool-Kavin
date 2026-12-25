# Lighthouse results

Tool: Lighthouse 13.9.1 (Node API, headless Chrome, default mobile config and the `desktop` config), target
`https://wonderful-meadow-0419ae200.4.azurestaticapps.net/quotes` (live), run from my laptop on 2026-12-25.
Raw data: `evidence/lighthouse-results.json` (final) and `evidence/lighthouse-results-before-prerender.json`.
No audit was disabled or skipped, and no API response was mocked.

## Final runs (after build-time prerendering)
| Form factor | Run | Perf | A11y | Best Pr. | SEO | FCP | LCP | TBT | CLS |
|---|---|---|---|---|---|---|---|---|---|
| Mobile | 1 | 98 | 100 | 100 | 100 | 1.1 s | 1.1 s | 160 ms | 0 |
| Mobile | 2 | 100 | 100 | 100 | 100 | 1.0 s | 1.0 s | 40 ms | 0 |
| Mobile | 3 | 100 | 100 | 100 | 100 | 1.0 s | 1.0 s | 80 ms | 0 |
| Desktop | 1 | 100 | 100 | 100 | 100 | 0.5 s | 0.5 s | 0 ms | 0 |
| Desktop | 2 | 100 | 100 | 100 | 100 | 0.5 s | 0.5 s | 0 ms | 0 |
| Desktop | 3 | 100 | 100 | 100 | 100 | 0.5 s | 0.5 s | 0 ms | 0 |

**Medians: mobile Performance 100, desktop Performance 100; Accessibility, Best Practices, SEO 100 in both.** Target (>= 95) met.
Three runs per form factor is a small sample; the lowest value was 98.

## History
| Stage | Mobile perf (runs) | Desktop perf (runs) | SEO |
|---|---|---|---|
| First measurement | 84 / 67 / 85 | 90 / 91 / 91 | 82 |
| + meta description, robots.txt, cache headers | 77 / 88 / 73 (median 77) | 96 / 73 / 92 (median 92) | 100 |
| + build-time prerender (final) | 98 / 100 / 100 (median 100) | 100 / 100 / 100 | 100 |

## What the reports showed (before the fix)
- LCP element: `span.hero-mark` (the decorative quote mark, 224 px tall text). LCP 2.9-3.1 s on mobile of which about 1.4 s was
  "element render delay": TTFB was only about 0.3 s, so the page was waiting for client-side rendering.
- Critical path: `index.html` -> `main.js` -> shared chunk(s) -> lazy `quotes-explorer` chunk, then Angular bootstrap. Nothing painted
  before that. CLS about 0.002, render-blocking resources none, font issues none, transfer only 78 kB.
- TBT swung from 0 to 980 ms between identical runs, so part of the earlier variance was this machine, not the page.
- Unused JavaScript flagged in the Angular core chunk (about 21 KiB): framework code, not removable by me without hurting behaviour.

## Change that fixed it: Angular static prerender (`@angular/ssr`)
Justification: the LCP was client-side rendering delay of content that does not depend on the user or the API, so rendering it at
build time removes the whole JavaScript chain from the first paint.
- `@angular/ssr@21.2.34` and `@angular/platform-server@21.2.28` (MIT, official, same 21.2 line as `@angular/core@21.2.28`; the latest
  22.x would not match). `outputMode: "static"`: no server, nothing new to host; SWA serves the generated HTML.
- Prerendered routes: `''` (meta-refresh redirect page), `/quotes`, `/login`. `/quotes/:id` (behind the auth guard) and `**` stay client-rendered.
- `/quotes` is prerendered in its **loading skeleton** state: the server does not call the API (the explorer calls `store.load()` only in the
  browser), and the real list is always fetched in the browser. So no stale or fake quotes are baked into the HTML.
- Browser-only access (`window.location`, `matchMedia`) in the explorer now goes through the injected `DOCUMENT`.
- `provideClientHydration()` reuses the server DOM; the live console shows no hydration warnings or errors.
- SWA: `navigationFallback` now rewrites to `/index.csr.html` (client shell for unknown and guarded routes). SWA needs a root
  `index.html` to deploy, which is why `''` is prerendered.
- Verified live: `/` redirects to `/quotes`, `/quotes` and `/login` serve prerendered HTML, `/quotes/1` still goes to `/login` when signed out,
  unknown paths show the not-found page, refresh button present on `/quotes` only, 479 Angular tests pass, API/auth behaviour unchanged.

Trade-off: the tab title on the prerendered list is "Quotes Explorer (0)" until data arrives (same as the previous first client state).
