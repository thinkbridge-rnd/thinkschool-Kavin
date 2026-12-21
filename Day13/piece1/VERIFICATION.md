# Day 13 Piece 1: Verification record

This file separates who checked what. Nothing here is claimed beyond what the linked evidence shows. All results are **local**, none are from GitHub CI.

## 1. Personal manual verification (done by me, in my browser and PowerShell)

Recorded as I reported them in `evidence/manual/manual-verification.txt`. Claude did not perform or observe these. My own screenshots are in `evidence/manual/`.

| # | Check | Result | Screenshot |
|---|---|---|---|
| 1 | `GET http://localhost:5171/api/quotes?page=1&size=20` (my normal backend) | 200, `[]` | `04-api-empty-response.png` |
| 2 | Populated isolated API on 5181 (frontend on 4201), same GET | 12 records with `id`, `author`, `text` | |
| 3 | `document.querySelectorAll('article').length` | 12 | `05-dom-verification.png` |
| 4 | API integrity | 12 quotes, 12 unique ids | |
| 5 | Author/text mapping | 12 API records, 12 cards, 12 correct, 0 incorrect | `06-author-mapping.png` |
| 6a | Empty search | 12 loaded, title `Quotes Explorer (12)` | `01-homepage.png` |
| 6b | Search `priya` | 3 of 12, all Priya Raman, title `(3)` | `02-author-search.png` |
| 6c | Search `Zzz` | 0 of 12, "No matching quotes", title `(0)` | `03-no-results.png` |
| 6d | Loaded count while filtering | stayed 12 | |
| 7 | Network: calls during filtering, measured from a fresh `window.testStart` | 0 (PASS) | `07-network-verification.png` |
| 7 | After one click on the refresh button | 1 API call since the marker | `07-network-verification.png` |

Measurement note: an earlier measurement counted every `/api/quotes` resource entry since page load, which included four historical requests. The corrected method sets `performance.now()` as a marker first and counts only entries with `startTime >= marker`. The screenshot shows the same method with a `refreshStart` marker for the refresh step. The screenshots were cropped for privacy before submission (section 9).

## 2. Claude automated verification (local)

| What | Result | Evidence |
|---|---|---|
| Clean-copy `npm ci`, production build, `ng test --watch=false` | 34 passed, 0 failed, 0 skipped; build has 0 warnings; initial bundle 158.19 kB raw / 45.89 kB transfer | `evidence/final/` |
| `computed` updates on a change to only `searchTerm` | `filteredQuotes_OnlySearchTermChanges_Recomputes` | same |
| `computed` updates on a change to only `quotes` | `filteredQuotes_OnlyQuotesChange_Recomputes` | same |
| No HTTP while filtering | `filtering_TypingManyTimes_MakesNoAdditionalHttpRequests` | same |
| Retry | `retry_AfterFailure_RequestsAgainAndShowsQuotes`, `error_RetryAfterServerError_ClearsErrorAndShowsQuotes` | same |
| Stale response ignored, refresh | `refresh_StaleResponseArrivesLate_IsIgnored`, `refresh_ButtonClicked_ReloadsAndReplacesQuotes` | same |
| Regression for the loaded-count bug | 9 of 31 failed on the original code, 34 of 34 pass now | `evidence/review/regression-FAILING-output.txt`, `regression-PASSING-output.txt`, `before-after.diff` |

The tests use `HttpTestingController`, so they prove the component's behaviour against fake HTTP responses, not against the real API.

## 3. Real API integration evidence

| Run | Backend | Quotes | Who ran it | Evidence |
|---|---|---|---|---|
| Automated, earlier | real QuotesApi on 5181, disposable DB, authenticated `POST /api/quotes` | **7** | Claude | `evidence/review/real-api-response.txt`, `real-api-seeded-*.png`, script `evidence/review/seed-real-api.ps1` |
| Manual, later | real QuotesApi on 5181, a second disposable DB seeded with the same method | **12** | Claude started the servers, **I** inspected the app | section 1 above; script `evidence/manual/seed-12-quotes.ps1`, proxy `evidence/manual/proxy.5181.json` |

These are two different runs with different data and databases. The 7-quote run has screenshots taken by Claude's headless browser. The 12-quote run has no automated screenshots, only my own. The 12-quote GET response was later captured from the still-running isolated API on 5181 into `evidence/manual/api-12-quotes.json`: HTTP 200, 12 records, ids 1 to 12 (12 unique), every record has exactly `id`, `author` and `text`. That file is the real response body, re-indented for readability (content unchanged). It is not a reproduction. The same URL through the proxy on 4201 also returned 200 at that time (status check only). The capture was made after your manual run, from the same server process.

The original local API on 5171 was only read (GET), never modified. `evidence/api-response.txt` is from the first run, when 5171 returned `[]`.

## 4. Fixture-based visual evidence

`evidence/review/before/screenshots-pre-fix/fixture-cards-*.png` were taken from a fixture (not the real API) to check the card layout at desktop, tablet and 320/390 px widths. They show the **old** hint text and are kept only as "before" evidence. They are not integration evidence.

## 5. Unverified scenarios

- GitHub Actions: `.github/workflows/day13-angular.yml` has been added but has **never run**. Until it runs on GitHub there is no CI result for this piece (section 6).
- Normal-motion animation was not visually checked in Claude's screenshots (they used reduced motion). I recorded no animation observations from my own browser checks either.
- Status-0 error message ("Can't reach the Quotes API") in a real browser: the dev proxy turns a stopped backend into a 5xx, so only the unit test covers it.
- More than 20 quotes, and the paging behaviour of the API against the UI: not tested; the UI has no paging.
- Browsers other than the one I used, Lighthouse/accessibility audits with real assistive technology, and production hosting (CORS).
- Exploitability of the 16 dev-toolchain audit findings was not tested (section 8).

## 6. Repository checks (git and CI)

Checked on 2026-12-21 (local):

- Branch `day13-piece1-angular-signals`, remote `origin` = `https://github.com/thinkbridge-rnd/thinkschool-Kavin.git`.
- After `git fetch origin`, `HEAD` and `origin/main` are the same commit (`8f7a412`), 0 commits ahead or behind. Everything for this piece is still untracked and uncommitted (`Day13/`).
- The existing `ci.yml` (build-and-test, sqlserver-integration, coverage-gate) and `day1-piece5.yml` only set up and run **.NET**. They have no Node setup, no `npm ci`, no `ng build` and no `ng test`, and they were not changed.
- New, separate `.github/workflows/day13-angular.yml`: on `ubuntu-latest`, read-only permissions, Node 24, npm cache from `quotes-ui/package-lock.json`, then `npm ci`, production build and `ng test --watch=false` in `Day13/piece1/quotes-ui`. Triggers: push/PR to `main` touching `Day13/piece1/quotes-ui/**` or the workflow, plus manual dispatch. Verified: the YAML parses; the pinned action SHAs match their tags (`actions/checkout` v7.0.1 is the same SHA used in `ci.yml`; `actions/setup-node` v7.2.0 was looked up with `gh api`); the same three commands pass locally. **Not verified: an actual GitHub run.** A workflow-schema linter (such as actionlint) was not available. Until it runs, the Angular results are local only.
- Ignored by `quotes-ui/.gitignore`: `node_modules`, `dist`, `.angular/cache`, `.vscode`. There are no `.db` files, tokens or `.env` files in the files to be committed (see `evidence/final/git-audit.txt`).

## 7. Notes on the evidence files

- `AGENT-BRIEF.md`: original brief and design instruction, verbatim. It contains one local path (`C:\Users\Kavin\...` as the expected directory), kept because it is part of the verbatim brief.
- `AGENT-OUTPUT.md` is the first generated version, unchanged. `AGENT-OUTPUT-REVISED.md` is the final code. The six source files in `quotes-ui/src/app/quotes/` (`.ts`, `.html`, `.css`, `quotes.service.ts`, `quote.model.ts`, `.spec.ts`) were compared with it and each appears in it exactly.
- Local paths in generated evidence were replaced with `<repo>` or `<temp>`.

## 8. Dependency audit (local, `evidence/final/dependency-audit.md`)

`npm audit`: 16 findings (15 moderate, 1 high), before and after, because no dependency changes were made. `npm audit --omit=dev`: 0. All findings are transitive packages (or the direct dev dependencies `@angular/cli` and `@angular/build` that pull them in) used for installing and building. `@angular/cli` and `@angular/build` 21.2.34 are already the newest 21.x, and npm's fixes are breaking (Angular 22). I did not use `--force` or overrides. The findings are reported, not suppressed.

## 9. Manual screenshot privacy review and cropping

I reviewed all seven screenshots. None shows credentials, tokens, passwords or other browser tabs. Before submission, six were cropped with a plain rectangular crop (no pixel was edited, redrawn or rearranged). The uncropped originals are kept outside the repository, and the filenames are unchanged.

| File | Crop (pixels, from top-left) | Removed | Kept |
|---|---|---|---|
| `01-homepage.png` | 1650 x 1608 of 1920 x 2891 | Browser profile photo and toolbar icons, and everything below the second row of cards. The original full-page capture has a scroll-stitching artefact that repeats some cards lower down, so only the header, search, loaded count and the first two complete rows are kept. This is a capture artefact, not an app defect: the DOM check (12 `article` elements, 12 unique ids, 12 correct mappings) is in `05` and `06`. | Tab title `Quotes Explorer (12)`, `localhost:4201`, search box, "Searches only the 12 quotes loaded", "Showing 12 of 12 loaded quotes", the first six cards |
| `02-author-search.png`, `03-no-results.png` | 1645 px wide, full height | Profile photo, favourites and Copilot buttons | Tab titles `(3)` and `(0)`, search terms, result counts, result cards / no-match state |
| `04-api-empty-response.png` | **not cropped** | none | The PowerShell prompt shows the Windows user name (`C:\Users\Kavin>`) on the same line as the command, so a rectangular crop would remove evidence. Re-capture from a neutral folder if you want it removed. |
| `05-dom-verification.png`, `06-author-mapping.png` | 1700 x 1020 of 1920 x 1080 | Windows taskbar (apps, notification badges, weather, clock), profile and extension icons, right edge of DevTools | Tab title, URL, complete console tables and results |
| `07-network-verification.png` | 1790 x 1020 of 1920 x 1080 | Windows taskbar and badges, profile photo | Measurement code, results table, "PASS" line, and the DevTools error badge |

In `05` to `07` the right edge of the DevTools panel (empty table-cell area and the `VMxxx:y` source links) is cut. Every table column and value remains. Two extension icons are still partly visible at the top right of `07`, because cropping further would have removed the DevTools error badge.

**Flagged for review: two DevTools errors.** `07-network-verification.png` shows a red error badge with `2` in DevTools. The earlier `05` and `06` show "No issues". The screenshots do not show what the errors are and I could not establish the cause. The measurement results in the same screenshot are unaffected. Before merging, open DevTools on the running app, check the Console, and add a one-line note here.
