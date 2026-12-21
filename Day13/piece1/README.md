# Day 13 Piece 1: Quotes Explorer (Angular 21, signals, zoneless, standalone)

## 1. Objective

Build a small Angular 21 app that lists quotes from the real Week-1 ASP.NET Core Quotes API and lets the user filter them by author or text. It has to use standalone components, signals (`signal`, `computed`, `effect`), zoneless change detection, `inject()` and the new control flow (`@if`, `@for` with `track`, `@switch`).

How it was built: Claude generated the first version from the brief in `AGENT-BRIEF.md`. I then reviewed it, found a real bug, and had it corrected. The details are in section 16 and in `VERIFICATION.md`.

## 2. Versions

| Tool | Version |
|---|---|
| Angular CLI / `@angular/build` | 21.2.34 |
| `@angular/core` | 21.2.28 |
| TypeScript | 5.9.3 |
| Test runner | Vitest 4.1.12 (jsdom), through `@angular/build:unit-test` |
| Node / npm | 24.14.1 / 11.20.0 |
| zone.js | not installed |

Source: `evidence/final/versions-and-results.txt`.

## 3. API contract

The app calls one endpoint, which is anonymous:

```
GET /api/quotes?page=1&size=20      -> 200 OK, application/json
```

The body is a bare JSON array (no envelope, no total count). Real output from a disposable database (`evidence/review/real-api-response.txt`):

```json
[
  { "id": 1, "author": "Mira Okafor", "text": "A calm mind notices what a busy one walks past." },
  { "id": 2, "author": "Jonas Lindqvist", "text": "Write the first draft for yourself, the second for your reader, and the third for the truth." }
]
```

The TypeScript model is `src/app/quotes/quote.model.ts` (`id: number`, `author: string`, `text: string`). Backend facts, read from `QuotesApi/Extensions/QuoteEndpointExtensions.cs` and `PaginationRules.cs`: `page` defaults to 1, `size` defaults to 10 and may not exceed 100, and invalid paging gets a 400 validation problem. The app always asks for page 1, size 20.

## 4. Folder structure

```
Day13/piece1/
  README.md, VERIFICATION.md
  AGENT-BRIEF.md             original brief + design instruction (verbatim)
  AGENT-OUTPUT.md            first generated version (unchanged)
  AGENT-OUTPUT-REVISED.md    final code after review (matches the source files)
  evidence/
    manual/                  my own browser/PowerShell checks, screenshots, 12-quote seed script
    review/                  regression tests (failing/passing), before/after diff, 7-quote real-API run
    final/                   final clean build/test output, dependency audit (before/after), git/CI audit
    *.txt                    first-run outputs
  quotes-ui/                 the Angular app
    proxy.conf.json          default dev proxy -> http://localhost:5171
    src/app/quotes/          quotes-explorer.{ts,html,css,spec.ts}, quotes.service.ts, quote.model.ts
    src/app/app.config.ts    zoneless + HttpClient providers
    src/main.ts, src/styles.css
```

Outside this folder there is one more file: `.github/workflows/day13-angular.yml` (Angular CI, see section 14).

## 5. Prerequisites

.NET 10 SDK (for the API), Node 24 with npm 11, PowerShell 5.1 or later (for the seed script). On a fresh clone run `npm ci` once in `quotes-ui`.

## 6. Running it

Backend, from the repo root. This uses the normal local database, so it starts empty:

```powershell
dotnet run --project QuotesApi\QuotesApi.csproj --launch-profile http   # 'http' profile = http://localhost:5171
```

Frontend, from `Day13/piece1/quotes-ui`:

```powershell
npm ci
npx ng serve            # http://localhost:4200, proxies /api to http://localhost:5171
```

An empty database shows the "No quotes yet" state, not an error.

## 7. Development proxy

`quotes-ui/proxy.conf.json` (wired in `angular.json` as `proxyConfig`) forwards `/api` to `http://localhost:5171`. The browser only talks to the dev server, so no CORS setup is needed in development. I did not find CORS configured in the API project, so deploying the frontend on a different origin would need either a reverse proxy or a CORS policy. The service uses a relative URL (`/api/quotes`).

## 8. Reproduce the populated 12-quote scenario

This uses a separate API instance and a throw-away database, so your normal 5171 backend and its database are not touched. From the repo root:

```powershell
# 1. Start an isolated API on 5181 with a NEW database file and add 12 quotes through the real, authenticated API
.\Day13\piece1\evidence\manual\seed-12-quotes.ps1 -DbPath $env:TEMP\quotes-manual-12.db
# 2. Start the frontend on 4201 against it, using the proxy file kept with the evidence
cd Day13\piece1\quotes-ui
npx ng serve --port 4201 --proxy-config ..\evidence\manual\proxy.5181.json
```

How the seeding works: the script starts QuotesApi in Development with `ConnectionStrings__DefaultConnection` pointing at the new file, uses the existing Development seed-user setting (`SeedUser__Email` / `SeedUser__Password`) with a random in-memory password, logs in at `POST /api/auth/login` and posts the quotes to `POST /api/quotes`. No authentication is bypassed and no backend code is changed. The script refuses to reuse an existing database file.

Stop it (only these ports):

```powershell
Get-NetTCPConnection -LocalPort 4201 -State Listen | % { Stop-Process -Id $_.OwningProcess -Force }
Get-NetTCPConnection -LocalPort 5181 -State Listen | % { Stop-Process -Id $_.OwningProcess -Force }
```

The 12 quotes are original text with fictional authors (some repeated, short to long), so searches such as "priya" (3 matches) and "zzz" (none) behave predictably.

## 9. Standalone architecture

There is no `NgModule` in the app. `src/main.ts` calls `bootstrapApplication(QuotesExplorer, appConfig)`. The single component `QuotesExplorer` (selector `app-root`) is standalone, and `app.config.ts` lists the providers (`provideHttpClient()`, `provideZonelessChangeDetection()`, `provideBrowserGlobalErrorListeners()`). The component has no `imports` array because the template only uses built-in control flow. The only `TestBed.configureTestingModule` calls are in the spec file, which is Angular's test API and not an application module.

## 10. Signals, computed and effect

In `quotes-explorer.ts`:

- `quotes = signal<Quote[]>([])`: the loaded data. `searchTerm = signal('')`: what the user typed. `status` and `errorMessage` hold the screen state.
- `filteredQuotes = computed(...)` is derived from `quotes()` and `searchTerm()`. It trims and lowercases the term and matches author or text. It never touches the network and re-runs only when one of those two signals changes. Tests: `filteredQuotes_OnlySearchTermChanges_Recomputes` and `filteredQuotes_OnlyQuotesChange_Recomputes`.
- `effect(...)` keeps the browser tab title as `Quotes Explorer (N)`. This is a side effect outside the template, which is what `effect` is for. The title is restored when the component is destroyed (`destroy_AfterTitleEffectRan_RestoresOriginalTitle`).
- The "Searches only the N quotes loaded" hint uses `quotes().length`, not `filteredQuotes()`, so it does not change while filtering.

## 11. Zoneless change detection

`provideZonelessChangeDetection()` is in `app.config.ts` and `zone.js` is not in `package.json`. Angular re-renders when a signal read by the template changes (or on events), not after any async task. That is why all state the template reads is a signal. In tests this means `await fixture.whenStable()` instead of `fixture.detectChanges()`.

## 12. inject()

Dependencies are taken with `inject()` as field initialisers: `inject(QuotesService)`, `inject(Title)`, `inject(DestroyRef)` in the component and `inject(HttpClient)` in `QuotesService`. There is no constructor parameter injection. The constructor holds only the load pipeline and the title effect, and both need an injection context, which `inject()` and `takeUntilDestroyed()` rely on.

## 13. @if, @for, track and @switch

In `quotes-explorer.html`:

- `@switch (status())` picks one of three screens: `loading` (skeleton cards), `error` (message and "Try again" button) or `success`.
- Inside `success`, `@if` chooses between the empty state ("No quotes yet"), the no-match state ("No matching quotes" with a clear button) and the card grid.
- `@for (quote of filteredQuotes(); track quote.id; ...)` tracks each card by the API `id`. When the filter changes, Angular reuses the DOM of cards that stay and only adds or removes the others, instead of rebuilding the list. The skeleton loop tracks its own placeholder number.

## 14. Tests and results

From `Day13/piece1/quotes-ui`:

```powershell
npm ci
npx ng build --configuration production
npx ng test --watch=false
```

Final local run in a clean copy (no `node_modules`, `.angular` or `dist`): **34 passed, 0 failed, 0 skipped**. The production build had **0 warnings** and an initial bundle of 156.88 kB raw / 45.31 kB transfer for JS plus 1.30 kB for global CSS (158.19 kB raw total). Details: `evidence/final/`. All tests use `HttpTestingController` and no real server. They cover: loading, success, empty, filtering (author, text, case, trim, no match), no extra HTTP calls while typing (`filtering_TypingManyTimes_MakesNoAdditionalHttpRequests`), error, retry (`retry_AfterFailure_RequestsAgainAndShowsQuotes`, `error_RetryAfterServerError_ClearsErrorAndShowsQuotes`), refresh, stale-response cancellation, the loaded-count hint, error messages, title cleanup and reduced motion. These are local results.

**Angular CI.** The existing workflows (`ci.yml`, `day1-piece5.yml`) only run .NET, so I added a separate `.github/workflows/day13-angular.yml`. It runs on `ubuntu-latest` with read-only permissions, Node 24 and an npm cache keyed on `quotes-ui/package-lock.json`. In `Day13/piece1/quotes-ui` it runs `npm ci`, `ng build --configuration production` and `ng test --watch=false`, and fails if any step fails. It triggers on pushes and pull requests to `main` that touch `Day13/piece1/quotes-ui/**` or the workflow file, and manually (`workflow_dispatch`). The tests need no backend. **This workflow has not run on GitHub yet, so there is no CI result.** I only checked that the YAML parses and that the same commands pass locally.

**Dependency audit.** `npm audit` reports 16 findings (15 moderate, 1 high), all in development tooling (Angular CLI/build and their transitive packages such as `tar`, `glob`, `minimatch`, `semver`, `css-what`). `npm audit --omit=dev` reports 0. I made no dependency changes: the Angular CLI/build packages are already on the latest 21.x, and every fix npm offers is a breaking change (for example Angular 22), which this piece excludes. I did not use `--force`. Details: `evidence/final/dependency-audit.md`.

## 15. Evidence

| What | Where |
|---|---|
| My manual browser and PowerShell checks (user-supplied) | `evidence/manual/manual-verification.txt` and screenshots `evidence/manual/01` to `07` |
| Final clean build and test output (two runs), versions | `evidence/final/` (`build-output*.txt`, `test-output*.txt`, `versions-and-results.txt`) |
| Dependency audit, before and after | `evidence/final/dependency-audit.md`, `audit-before*`, `audit-after*` |
| Git and CI audit | `evidence/final/git-audit.txt` |
| Actual 12-record API response | `evidence/manual/api-12-quotes.json` |
| 12-quote setup script and proxy | `evidence/manual/seed-12-quotes.ps1`, `evidence/manual/proxy.5181.json` |
| Review: failing and passing regression runs, diff, before-code | `evidence/review/` (`README.md` explains each file) |
| Real API run, 7 quotes (automated) | `evidence/review/real-api-response.txt`, `real-api-seeded-*.png` |
| Full distinction between manual, automated, real and fixture evidence | `VERIFICATION.md` |

## 16. Genuine AI review corrections

**Bug 1: wrong loaded count.** The generated template said `Searches only the {{ pageSize }} quotes loaded on this page.` where `pageSize` was the constant 20 that is sent as the `size` query parameter. That is the number requested, not the number received. With 12 quotes the page said "20", and with an empty array it still claimed 20 quotes were loaded. It was identified during the independent review of the generated template: the API can return fewer than `size` items, so the requested size is not the loaded count. The fix is `quotes().length` with singular/plural wording, and the hint is hidden while loading, on error and when there are no quotes. A test that returns exactly 20 quotes cannot catch it, because `pageSize` and the real count are both 20 there. The 20-quote test (`hint_TwentyQuotesLoaded_ShowsTwenty`) passes on the original code for that reason (it is not among the 9 failures), and that coincidence is why the bug survived. The regression tests use 0, 1, 3 and a filter that matches fewer than were loaded. Run on the original code, 9 of the 31 tests at that time failed (`evidence/review/regression-FAILING-output.txt`); with the fix all pass (`regression-PASSING-output.txt`). The diff is `evidence/review/before-after.diff` and the old files are in `evidence/review/before/`. My own 12-quote check showed "Searches only the 12 quotes loaded on this page." (`evidence/manual/07-network-verification.png`).

**Bug 2: misleading error text.** Every failed request showed a message that said the backend wasn't responding, even for a 500 or 404. Now `describeError()` in `quotes-explorer.ts` maps status 0 to "Can't reach the Quotes API", 5xx to "ran into a problem" and other codes to "could not be completed (HTTP n)". The response body is never displayed. Tests: the three `error_*` tests and `error_RetryAfterServerError_ClearsErrorAndShowsQuotes`.

## 17. API contract risks and limitations

- The list endpoint returns a bare array with no total count. The UI cannot show "page 1 of N" and cannot tell whether more quotes exist beyond the 20 requested. Search only covers the loaded page, and the UI says so.
- There is no paging UI. Quotes beyond the first 20 are not reachable from this app.
- Search is client-side only. A server-side search endpoint would be needed to search all quotes.
- CORS is not configured in the API project as far as I found, so outside the dev proxy a separate origin would be blocked.
- Through the dev proxy, a stopped backend shows up as a 5xx, so the browser shows the "ran into a problem" message. The status-0 message is covered by an automated test only.
- Normal-motion animations were not visually checked in Claude's automated screenshots (those used reduced motion). My own browser checks did not record any animation observations (see `VERIFICATION.md`).
- `evidence/manual/07-network-verification.png` shows a DevTools error badge (2) whose cause is not established (`VERIFICATION.md` section 9). The measurement results in that screenshot are unaffected.
- `npm audit` reports 16 findings (15 moderate, 1 high) in the dev toolchain, none in production dependencies; they cannot be fixed without leaving Angular 21 (section 14). The Angular CI workflow has not run on GitHub yet.

## 18. What I learned and what would break this

- A signal-based `computed` is the right place for filtering. It replaces extra state and manual "update the list" code.
- Zoneless apps only update on signal changes and events. A plain field changed in a callback would not re-render.
- A test with convenient numbers (exactly 20 records) can hide a bug. Test values should make the wrong answer different from the right one.
- Using the API's `id` for `track` keeps card DOM stable while filtering.

What would break it: the API changing the array into an envelope such as `{ items, total }`; renaming `id`, `author` or `text`; the API running on a port other than 5171 without changing `proxy.conf.json`; adding a component field that the template reads but that is not a signal; or removing `switchMap`, which would let a slow old response overwrite a newer one.
