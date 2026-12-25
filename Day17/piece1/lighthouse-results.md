# Lighthouse results

Tool: Lighthouse 13.9.1 (Node API, headless Chrome, default mobile and `desktop` presets), target
`https://wonderful-meadow-0419ae200.4.azurestaticapps.net/quotes`, run from my laptop on 2026-12-25 with Docker Desktop and
other apps running. Raw data: `evidence/lighthouse-results.json`. No audit was disabled or skipped.

## Final runs (after the SEO/caching changes)
| Form factor | Run | Perf | A11y | Best Pr. | SEO | LCP | TBT | CLS |
|---|---|---|---|---|---|---|---|---|
| Mobile | 1 | 77 | 100 | 100 | 100 | 3.1 s | 640 ms | 0.002 |
| Mobile | 2 | 88 | 100 | 100 | 100 | 3.1 s | 180 ms | 0.002 |
| Mobile | 3 | 73 | 100 | 100 | 100 | 2.9 s | 980 ms | 0.002 |
| Desktop | 1 | 96 | 100 | 100 | 100 | 1.2 s | 100 ms | 0.003 |
| Desktop | 2 | 73 | 100 | 100 | 100 | 0.5 s | 750 ms | 0.003 |
| Desktop | 3 | 92 | 100 | 100 | 100 | 1.2 s | 0 ms | 0.003 |

**Medians:** mobile Performance **77**, desktop Performance **92**; Accessibility, Best Practices and SEO **100** in both.

**The Performance target (>= 95) was NOT met.** Only one desktop run reached 96.

## Before (first measurement, same method)
Mobile performance 84 / 67 / 85, desktop 90 / 91 / 91; SEO **82** (missing meta description and robots.txt); a11y and best practices 100.

## Changes made
- SEO: meta description, descriptive `<title>`, `theme-color`, `robots.txt` (SEO 82 -> 100).
- Caching and headers on the SWA (`staticwebapp.config.json`): long immutable cache for hashed JS/CSS, `nosniff`, referrer policy.
- Already in place: critical CSS inlined, `modulepreload`, lazy routes, zoneless change detection, 78 kB transfer, CLS about 0.

## Why performance is still below target (honest analysis)
- The LCP element is the decorative quote mark in the hero (`span.hero-mark`); 1.4 s of the LCP is "element render delay": the page is
  client-side rendered, so nothing paints until Angular has downloaded and run a 3-level module chain. FCP is about 1.0 s.
- TBT is very noisy between identical runs (0 to 980 ms), which points to load on this machine (Docker Desktop was running and I was not
  permitted to stop it). Lighthouse's own `Unattributable` main-thread time was about 1.8 s in one run.
- Likely real fix (not done): prerender the static hero (Angular SSG via `@angular/ssr`) so the LCP element is in the HTML. That adds a
  dependency and touches `window`-using code (interceptor, guards), so I left it as a follow-up rather than rush it.
- Suggested re-measure: run on a quiet machine or in a CI job (Lighthouse CI) before claiming a pass.
