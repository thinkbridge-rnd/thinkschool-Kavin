# VERIFICATION (Day 14 Piece 1 review). All results are local, run 2026-12-22.

Commands run from `Day13/piece1/quotes-ui/` unless noted. Output files are in `evidence/review/`.

| Check | Result | Kind |
|---|---|---|
| `tsc` app and spec projects | clean | local |
| `npx ng test --watch=false` (final, once) | **239 passed, 0 failed** (previous 232 + 7 new); the 79 Day 13 tests unchanged | local, mocked HTTP, jsdom |
| `npx ng build` | success, **0 warnings**, initial 249.63 kB raw / 66.24 kB transfer (was 248.72 / 65.89); budgets unchanged | local |
| `e2e/browser-a11y.mjs` (keyboard, real key presses, Chrome) | **53 of 53** passed; axe **0 violations in 10 states** (before: 1 `region` finding per state in the hero) | local, browser, API mocked |
| `e2e/review-regressions.mjs` (items 1 to 5) | **16 of 16** passed. Before the fixes: item 1 geometry 0 of 4; items 2, 3, 4 failed (11 of 16) | local, browser, API mocked |
| `e2e/real-backend.mjs` | **37 of 37** passed against a throwaway instance of the unmodified API (temp SQLite, random key and account, own port 5199, stopped afterwards; your `QuotesApi` and secrets untouched) | **real** |
| `e2e/contrast-review.mjs` | 21 of 23 sampled nodes pass; the 2 sampler artifacts are explained in REVIEW.md | local, browser |
| Snapshot checksums | `sha256sum -c evidence/original-output/SHA256SUMS.txt`: **21 of 21 OK**; `AGENT-BRIEF.md` and `AGENT-OUTPUT.md` not edited | local |

New unit tests (7): unchanged rejected resubmit sends no POST; editing only the other field still blocks; opener and submit names
differ; 401 then sign-in sends nothing automatically; 500 then user resubmit sends a new POST; a new quote absent from page 1 is
identified; a displayed quote keeps the short message.

Final pass re-run after the wording change (local): unit tests 239 of 239, production build 0 warnings (249.63 kB / 66.23 kB), browser keyboard run 53 of 53 with 0 axe violations, review regressions 16 of 16. Real-API run (37 of 37) was not repeated: the change is two message strings and no request, so it was reused. Manual evidence: 14 screenshots, see `evidence/INDEX.md`.

## Not verified
CI (not run, nothing pushed), screen readers, other browsers, manual keyboard and contrast review, real 403/500/503 (mocked only).

## Manual commands
```
cd Day13/piece1/quotes-ui
npx ng test --watch=false
npx ng build
npx ng serve --port 4311        # then, in a second terminal:
node e2e/browser-a11y.mjs http://localhost:4311 ../../../Day14/piece1/evidence/review/browser-mocked
node e2e/review-regressions.mjs http://localhost:4311 ../../../Day14/piece1/evidence/review/after
node e2e/contrast-review.mjs http://localhost:4311 ../../../Day14/piece1/evidence/review/contrast-sampling.json
cd ../../../Day14/piece1/evidence/original-output && sha256sum -c SHA256SUMS.txt
```
The real-backend script needs your own throwaway API instance and `E2E_EMAIL` / `E2E_PASSWORD` (see its header).
