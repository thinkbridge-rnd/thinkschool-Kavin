# Verification: Day 16 Piece 1

All results below are **local** (this machine), produced on 2026-12-24 from branch `day16-piece1-routing-guards`
(base commit `4594830`, the merge of PR #63; working tree uncommitted). No GitHub CI run exists for this change.
Environment: Node v24.14.1, npm 11.20.0, .NET SDK 10.0.404, Chrome 159.0.8154.110, Windows 11.

## 1. Baseline (before any change)

`npm ci` then `npx ng test --watch=false`: **14 files, 389 tests passed**. `npx ng build`: initial total **311.95 kB**
(79.11 kB transfer), single `main` chunk.

## 2. Results of the first pass (before the review corrections; final numbers are in section 9)

`npx ng test --watch=false`:

```
 Test Files  20 passed (20)
      Tests  458 passed (458)
   Duration  12.02s (transform 2.95s, setup 15.12s, import 6.80s, tests 25.02s, environment 58.60s)
```

Per file (verbose reporter): app.routes.spec 23 (new), app.spec 8 (new), auth.guard.spec 6 (new), auth.interceptor.spec 11,
auth.spec 26, return-url.spec 23 (new), api-error.spec 29, interceptor-chain.spec 8, retry.interceptor.spec 23,
dev-paging.spec 4, quote-api-errors.spec 18, quote-create.spec 76, quote-create-host.spec 20, quote-create-signal.spec 44,
quote-detail-page.spec 32 (new), quote-id.spec 22 (new), quotes-detail.spec 2 (was 45), quotes-explorer.http.spec 9
(was 11), quotes-explorer.spec 34, quote-validators.spec 40. Total 458.

**Count change: 389 - 45 removed + 114 added = 458.** The 45 removed tests exercised the in-page side panel, which was
replaced by the routed page (see README section 6 for what moved and what has no routed equivalent).

`npx ng build --configuration production` (the command CI uses in `.github/workflows/day13-angular.yml`): success, no
warnings or errors.

## 3. Requirement to test map

| Required test | Test(s) |
|---|---|
| Authenticated guard passes | `auth.guard.spec`: canActivate_SignedIn_AllowsNavigation |
| Anonymous guard redirects | `canActivate_Anonymous_RedirectsToLoginWithReturnUrl`, `..._KeepsTheQueryString...` |
| Expired credentials redirect | `canActivate_ExpiredToken_RedirectsToLoginAndMarksTheSessionExpired`; `app.routes.spec` detailRoute_TokenExpiresBeforeNavigation... |
| Valid ID calls exact endpoint | `quote-detail-page.spec` route_ValidId_CallsTheExactDetailEndpointWithGet, route_MaxInt32Id_IsAccepted |
| Invalid IDs: zero HTTP requests | `quote-detail-page.spec` route_InvalidId_* (9 inputs), `quote-id.spec` (22), `app.routes.spec` detailRoute_SignedInWithInvalidId... |
| Missing quote shows 404 state | route_Missing404_ShowsNotFoundWithoutRetryButton, detail_Missing404_ShowsNotFoundAndIsNotRetried, detailRoute_Missing_ShowsNotFoundState |
| Param change updates quote | paramChange_SameComponentNewId_FetchesAndShowsTheNewQuote (also asserts the component is reused) |
| Stale responses cannot overwrite | paramChange_WhileFirstRequestPending_CancelsTheFirstRequest, ..._ResponseForOldIdArrivesAfterNewId_IsIgnored, ..._StaleErrorAfterNewerSuccess..., detail_NavigatingToAnotherQuoteDuringRetryBackoff_CancelsTheStaleRetryChain |
| Login return navigation | `app.routes.spec` login_AfterGuardRedirect_ReturnsToTheRequestedQuote, login_Success_ReplacesTheLoginEntryInHistory, unsafe returnUrl (4), login_NoReturnUrl, login_AlreadySignedIn |
| Unknown route handling | `app.routes.spec` unknownRoute_* (/nope, /quotes/1/extra, /login/extra, /Quotes) |
| Existing functionality | the 389-baseline tests that remain (list, search, create forms Reactive + Signal, auth, interceptors) all pass |
| Lazy chunk not loaded early | `app.routes.spec` detailRoute_Anonymous_...WithoutLoadingTheChunk, listRoute_Visited_DoesNotLoadTheDetailChunk, detailRoute_SignedIn_LoadsTheChunkOnce... |

HTTP is mocked in these unit/integration tests (`HttpTestingController`): they prove what the client sends and how
it reacts, not how the API answers. The API answers are covered in section 6.

## 4. Targeted mutation checks (new security/reliability guarantees only)

Each mutation was applied to the source, the owning spec file run, and the file restored (`git status` confirms
restored). All 7 were detected.

| # | Mutation | Result |
|---|---|---|
| M1 | guard always returns true | 4 tests failed |
| M2 | guard uses `signedIn()` instead of `accessToken()` (ignores expiry) | 1 test failed |
| M3 | `parseQuoteId` range check removed | 1 test failed |
| M4 | id regex allows zero and leading zeros | 2 tests failed |
| M5 | `returnUrl` /login-loop check removed | 2 tests failed |
| M6 | detail page `switchMap` replaced by `mergeMap` | 10 tests failed |
| M7 | login page uses the raw `returnUrl` (no sanitizer) | 4 tests failed |

Not mutated (by design): the `//` prefix check in `sanitizeReturnUrl`. It is redundant with the origin check
(defense in depth), so removing only it is an equivalent mutant.

## 5. Build output and lazy chunks

Production build, after the change:

```
Initial chunk files | Names             |  Raw size | Estimated transfer size
chunk-UGSOTOTN.js   | -                 | 266.44 kB |                72.19 kB
main-WUP3VSH2.js    | main              |   6.18 kB |                 2.48 kB
chunk-ZGNMXWOA.js   | -                 |   3.00 kB |                 1.25 kB
styles-5KVI73H4.css | styles            |   1.64 kB |               688 bytes
chunk-DMG52ABC.js   | -                 |   1.31 kB |               578 bytes
chunk-PLF7LWI3.js   | -                 | 171 bytes |               171 bytes
                    | Initial total     | 278.74 kB |                77.35 kB

Lazy chunk files    | Names             |  Raw size | Estimated transfer size
chunk-B5BHAA4A.js   | quotes-explorer   |  82.80 kB |                18.63 kB
chunk-XLDOEJH2.js   | -                 |  41.18 kB |                 9.87 kB
chunk-EF6PEL2H.js   | quote-detail-page |   6.01 kB |                 2.13 kB
chunk-HTNCSN23.js   | login-page        |   2.17 kB |                 992 bytes
chunk-YAY6TVET.js   | not-found-page    |   1.09 kB |                 533 bytes
chunk-CFB3FBPO.js   | -                 | 456 bytes |                456 bytes
```

Initial total 311.95 kB -> 278.74 kB (-33.2 kB raw) because the list page and forms are now lazy.

Inspection of `dist/quotes-ui/browser` (strings that exist only in each component template):

* detail template text appears **only** in `chunk-EF6PEL2H.js` (`quote-detail-page`); login only in `chunk-HTNCSN23.js`;
  not-found only in `chunk-YAY6TVET.js`; list only in `chunk-B5BHAA4A.js`.
* `main-WUP3VSH2.js` reaches all four through dynamic `import()` of those chunks (and contains none of their template text).
* `index.html` `modulepreload` entries: `chunk-PLF7LWI3.js`, `chunk-DMG52ABC.js`, `chunk-ZGNMXWOA.js`,
  `chunk-UGSOTOTN.js` (the four **initial** chunks). None of the four page chunks is preloaded.
* A first probe that searched `main` for "valid quote link" matched route `title` strings, not component code; the
  template-only strings above are the reliable check.

## 6. API contract evidence

Source: `QuotesApi/Extensions/QuoteEndpointExtensions.cs` (`GET /` and `GET /{id:int}` have no
`RequireAuthorization`; only POST and DELETE do), `Models/QuoteResponse.cs` (`record QuoteResponse(int Id, string Author, string Text)`).

Live probe against an **isolated** API (temporary SQLite file, port 5199; your running API on 5171 was not written to).
File: `evidence/contract/live-api-probe.txt`:

```
# Live API contract probe: isolated API (ASP.NET Core 10, Development, temporary SQLite file, http://127.0.0.1:5199).
# Run 2026-12-24 on branch day16-piece1-routing-guards. Two quotes were created first with a bearer token
# (token and password are not recorded). Every GET below was sent WITHOUT an Authorization header.

GET /api/quotes?page=1&size=20 [no Authorization header] -> 200 application/json; charset=utf-8
  body: [{"id":1,"author":"Probe Author One","text":"First probe quote."},{"id":2,"author":"Probe Author Two","text":"Second probe quote."}]
  array=true count=2 keys=author,id,text idType=number
GET /api/quotes/1 [no Authorization header] -> 200 application/json; charset=utf-8 | {"id":1,"author":"Probe Author One","text":"First probe quote."}
GET /api/quotes/999999 [no Authorization header] -> 404 (none) | <empty body>
GET /api/quotes/0 [no Authorization header] -> 404 (none) | <empty body>
GET /api/quotes/-1 [no Authorization header] -> 404 (none) | <empty body>
GET /api/quotes/abc [no Authorization header] -> 404 (none) | <empty body>
GET /api/quotes/1.5 [no Authorization header] -> 404 (none) | <empty body>
GET /api/quotes/2147483647 [no Authorization header] -> 404 (none) | <empty body>
GET /api/quotes/2147483648 [no Authorization header] -> 404 (none) | <empty body>
GET /api/quotes/99999999999999999999 [no Authorization header] -> 404 (none) | <empty body>
```

Conclusions: bare array of `{id, author, text}`; `id` is an integer; detail works **without a token**; every
non-integer, zero, negative, overflow and unknown id is an empty-body 404. (The API on 5171, from the `day14-piece2`
worktree, had an empty database and returned `[]`/404 for the same read-only GETs.)

## 7. Automated real-browser run (NOT the manual verification)

`e2e/routing-browser.mjs`: Playwright + system Chrome against the Angular dev server (port 4201, proxy to the isolated
API) and the isolated API above, throwaway account via environment variables (never printed or stored).
Results file: `evidence/automated/routing-browser-results.json`; one automated screenshot
`evidence/automated/automated-detail-desktop.png`.

Run history (all kept honest):

1. **30/38**: 1 real defect (axe `heading-order` on /login: `h1` then `h3`) fixed in the app by letting `SignInForm`
   render the page `h1`; 7 failures were **script timing races** (`networkidle` fired before lazy routes issued
   their requests; my fallback script could not remove my own wrapper), fixed in the script.
2. **38/39**: one axe `region` (moderate) on /login that did **not** reproduce afterwards.
3. **39/39**, then **39/39** again.

Checks that passed in the final runs: anonymous deep link redirects to `/login?returnUrl=%2Fquotes%2F1` with zero
detail calls; list public; cards are `/quotes/:id` links; login returns to the requested quote; detail GET exactly once;
`replaceUrl` keeps Back off the login entry; refresh signs out; list->detail and detail->list view transitions run and
become `ready`; shared element name `quote-2`; focus moves to `main`; search term kept and no skeleton after Back;
5 invalid ids show the invalid state with 0 detail calls; 999999 calls the endpoint once and shows "Quote not found";
unknown route shows the friendly page; param change shows the new quote; axe: no violations on login, list, detail,
not-found and unknown-route pages; reduced motion skips the transition (`ready` rejected) yet navigation completes;
with `startViewTransition` removed, navigation still works.

## 8. Not verified (do not read as passing)

* **Manual browser verification: PARTIAL** ([MANUAL-TESTING.md](MANUAL-TESTING.md)). Kavin supplied 12 own evidence items in
  `evidence/manual/` (rows 3, 5 and 7 PASS; 2, 6, 12, 13, 20 PARTIAL; the rest PENDING). This file's first version said the
  folder was empty because it was written before those items existed.
* Firefox and Safari, real touch devices, screen readers, and any visual judgement of the transition smoothness.
* Backend test suite not run: backend untouched (`git status` shows no change under `QuotesApi/`).
* GitHub CI: not run for this change.
* Entra ID sign-in path: untouched, not exercised by this piece.

## 9. After the independent review corrections (2026-12-24, all local)

Corrections: B1 (exact active-link matching) and A1 (response id must match the requested id). Details, RED/GREEN output
and before/after code: [AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md).

| Check | Result |
|---|---|
| New tests written first, run against the old code (RED) | 8 failed, 49 passed in `app.spec` + `quote-detail-page.spec` |
| Same two spec files after the fix (GREEN) | 57 passed (57) |
| Full suite `npx ng test --watch=false` | **20 files, 475 tests passed** (458 + 17 new), 11.94 s |
| `npx ng build --configuration production` | success, no warnings; initial total **278.91 kB** (77.43 kB transfer), was 278.74 kB |
| Prettier on the 5 edited files | clean |
| Mutants M8 (response-id check removed) | 3 tests failed (killed) |
| M9 (exact matching removed) | 5 tests failed (killed) |
| M10 (mismatch reported as 404) | 3 tests failed (killed) |
| M1 to M7 | not re-run: the changed code does not touch them; the full suite (which contains their killing tests) passes |
| Automated Chrome run `e2e/routing-browser.mjs` against an isolated real API (port 5199, temp SQLite, throwaway user) | **39/39** |
| Simulated mismatch in real Chrome (the request for `/quotes/2` fulfilled with `{id:1,...}` by the test tool) | friendly alert shown, `Wrong quote` not in the DOM, one detail GET, Try again then showed Quote #2 |
| Nav `aria-current` in real Chrome | none on `/quotes/2`, `page` on `/quotes` |
| Back from detail (automated Chrome) | list scroll, search text and card count restored, no skeleton, one revalidating GET |
| `git diff --check` | no whitespace errors reported for tracked files |

The "simulated mismatch" row is a controlled test of the Angular code. It is **not** an observation of a live API defect.
