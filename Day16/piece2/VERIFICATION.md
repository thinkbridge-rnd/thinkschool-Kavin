# Day 16 Piece 2: verification

All results here are **local** (Windows, Node 24.14.1, Chrome via Playwright). GitHub CI results are reported on the pull request.
Date of runs: 2026-12-24.

> **Updated after the independent review (section 7 at the end).** Sections 2 to 5 describe the first round; the final numbers are in section 7.

## 1. Baseline (before any change, branch at `cfa66c2`)

| Step | Result |
|---|---|
| `npm ci` | succeeded (install-scripts notice only) |
| `npx ng test --watch=false` | **20 files, 475 tests passed**, 13.10 s |

## 2. Final

| Step | Result |
|---|---|
| `npx ng test --watch=false` | **21 files, 507 tests passed**, 13.98 s |
| `npx ng build --configuration production` | success, no warnings. Initial total **278.91 kB** (77.41 kB transfer). Piece 1 recorded 278.91 kB / 77.43 kB. |
| Prettier (my new/edited files) | `quotes-store.ts`, `quotes-store.spec.ts`, `quotes-explorer.ts/.html`, `e2e/store-browser.mjs` clean. `quotes-explorer.css` was not Prettier-clean at `HEAD` (two long lines); I left those two rules as they were and only added my block. |
| `e2e/store-browser.mjs` (real isolated API + Chrome) | **26/26** (5 API checks, 21 UI checks), first run |
| `e2e/routing-browser.mjs` (existing Piece 1 browser run, real isolated API + Chrome) | **39/39** |
| Backend | untouched, backend tests not run |

### Test count explanation: 475 to 507 (+32)

| File | Before | After | Note |
|---|---|---|---|
| `quotes-store.spec.ts` | 0 | **36** | new |
| `quotes-explorer.spec.ts` | 34 | **30** | 9 removed or rewritten, 5 added |
| all other files | 441 | 441 | one assertion changed in `quote-create.spec.ts`, count unchanged |

Removed from `quotes-explorer.spec.ts` (7 tests that wrote `component.quotes.set(...)` / `component.searchTerm.set(...)`, which the read-only store no longer allows). Their rules are now tested on the store itself:

| Removed | Now covered by |
|---|---|
| `filteredQuotes_SearchByAuthor_ReturnsOnlyThatAuthor` | `setSearchTerm_Author_ReturnsOnlyThatAuthor` (store) + `search_TypingAuthor_ShowsOnlyMatchingCards` (page) |
| `filteredQuotes_SearchByText_...` | `setSearchTerm_QuoteText_ReturnsQuotesContainingText` |
| `filteredQuotes_MixedCaseTerm_...` | `setSearchTerm_MixedCase_MatchesCaseInsensitively` |
| `filteredQuotes_PaddedTerm_IsTrimmed` | `setSearchTerm_PaddedTerm_IsTrimmed` |
| `filteredQuotes_WhitespaceOnlyTerm_...` | `setSearchTerm_WhitespaceOnly_ReturnsEveryQuote` |
| `filteredQuotes_OnlySearchTermChanges_Recomputes` | `clearSearch_AfterSearching_RestoresEveryQuote`, `counts_WhileFiltering_...` |
| `filteredQuotes_OnlyQuotesChange_Recomputes` | `refresh_Response_ReplacesTheArrayInsteadOfMutatingIt` |

Rewritten because the behaviour changed on purpose:

| Old | New | Why |
|---|---|---|
| `refresh_ButtonClicked_ReloadsAndReplacesQuotes` (expected `status` to be `loading`) | `refresh_ButtonClicked_KeepsQuotesVisibleThenReplacesThem` | refresh now keeps the list |
| `destroy_RequestInFlight_CancelsSubscription` | `destroy_RequestInFlight_KeepsStoreRequestAndNextVisitReplacesIt` | the root store, not the page, owns the request. Store-level cancel on destroy is tested in `destroy_RequestInFlight_CancelsTheSubscription` |
| `quote-create.spec.ts` `listRefresh_FailsAfterSuccessfulCreation_...` asserted `Couldn't load quotes` | asserts the `.refresh-failed` banner **and** that the 2 cards remain | failed refresh keeps the list |

Added to the page spec: `search_ClearButton_RestoresAllCards`, `refresh_Fails_ShowsBannerAndKeepsPreviousQuotes`. No test was deleted without a replacement, no assertion was weakened (the changed ones were made stricter: they also check the cards).

## 3. The 23 requested test areas

| # | Area | Test(s) in `quotes-store.spec.ts` unless noted |
|---|---|---|
| 1 | Initial state | `initialState_BeforeAnyLoad_IsEmptyAndIdle` |
| 2 | Loading | `load_RequestInFlight_IsInitialLoading` |
| 3 | Success | `load_BareArrayResponse_StoresQuotesAndSucceeds` |
| 4 | Exact endpoint + query | `load_DefaultPaging_CallsExactRealEndpointWithPageAndSize` (`/api/quotes?page=1&size=20`) |
| 5 | Bare array | same test; `load_ItemsWrapperInsteadOfBareArray_IsRejectedAsUnexpectedResponse` for the negative |
| 6 | Empty array | `load_EmptyArray_IsSuccessWithEmptyState`, `refresh_EmptyResponseAfterPopulated_...` |
| 7 | Error + friendly message | `load_ServerError_SetsErrorWithFriendlyMessageAndNoBodyLeak` |
| 8 | Retry | `retry_AfterInitialFailure_...`, `retry_SucceedsAfterFailedRefresh_...` |
| 9 to 11 | Author, text, case | `setSearchTerm_Author_...`, `..._QuoteText_...`, `..._MixedCase_...` |
| 12 | Clear search | `clearSearch_AfterSearching_RestoresEveryQuote` |
| 13 | No matches | `setSearchTerm_NoMatch_ReportsNoMatchesNotEmptyApi` |
| 14 | Zero extra HTTP | `setSearchTerm_ManyChanges_MakesZeroAdditionalHttpRequests`; page: `filtering_TypingManyTimes_MakesNoAdditionalHttpRequests` |
| 15 | Counts | `counts_WhileFiltering_LoadedStaysAndFilteredFollowsTheTerm` |
| 16 | Concurrent refresh | `refresh_TwoOverlappingRequests_CancelsFirstAndKeepsLoadingUntilSecond` |
| 17 | Stale cannot overwrite | `QuotesStore with responses that arrive out of order`: 4 tests (older success, older failure, older while newer pending, older page) |
| 18 | Refresh failure with data | `refresh_FailsWithExistingData_KeepsQuotesAndReportsRefreshFailure`; page: `refresh_Fails_ShowsBannerAndKeepsPreviousQuotes` |
| 19 | Create then revalidate | `refresh_AfterSuccessfulCreate_RevalidatesAndShowsServerList`; page wiring `(created)="reload()"` exercised in `quote-create.spec.ts` (existing create-then-refresh tests, all pass) |
| 20 | Back from detail | `QuotesStore across list -> detail -> back navigation` (router harness) |
| 21 | Page/size | `load_DifferentPageAndSize_...`, `load_SamePagingAgain_...`, `refresh_AfterPagingChange_...` |
| 22 | Components cannot write | `publicSignals_AtRuntime_ExposeNoSetOrUpdate`, `publicSignals_AtCompileTime_CannotBeWrittenFromOutside` (`@ts-expect-error`, enforced at spec compile time) |
| 23 | Routing, guards, interceptors | the existing 441 unchanged tests (`app.routes.spec`, `auth.guard.spec`, `auth.interceptor.spec`, `interceptor-chain.spec`, `retry.interceptor.spec`, `quotes-explorer.http.spec`) pass; plus `routing-browser.mjs` 39/39 |

## 4. Targeted mutation check

One mutant on the key guarantee: in `quotes-store.ts`, `switchMap` replaced by `mergeMap` (every request kept alive).
Run: `npx ng test --watch=false --include=src/app/quotes/quotes-store.spec.ts`.
Result: **5 failed, 31 passed (36)**. Killed by: `refresh_TwoOverlappingRequests_...`, `refresh_OlderResponseArrivesAfterNewer_...`, `refresh_OlderFailureArrivesAfterNewerSuccess_...`, `refresh_OlderResponseWhileNewerPending_...`, `load_PagingChangedWhileOlderPagingInFlight_...`. The original file was restored byte for byte (checked with `diff`). Other mutants were not run.

## 5. Real API verification (isolated, not your database)

* API: `dotnet run` of this worktree's `QuotesApi`, Development, `http://127.0.0.1:5199`, temporary SQLite file in the session scratch folder, throwaway user and random signing key from environment variables (never printed or stored). Stopped afterwards. Nothing was listening on 4200 or 5171 when I checked, and I did not touch those ports.
* Angular dev server on 4201 with a temporary proxy file pointing at 5199 (the repo's `proxy.conf.json` is unchanged).
* Contract evidence: [evidence/contract/live-api-probe.txt](evidence/contract/live-api-probe.txt): bare array, keys exactly `author,id,text`, numeric id, public GET, `401` for POST without token, `201` with token, `400` for `size=101`, `size=0`, `page=0`, `page=abc`, `page=99` answers `[]`.
* `store-browser.mjs` results: [evidence/automated/store-browser-results.json](evidence/automated/store-browser-results.json), one automated screenshot `evidence/automated/automated-after-create.png`.
* `routing-browser.mjs` results: [evidence/automated/routing/routing-browser-results.json](evidence/automated/routing/routing-browser-results.json). It was run on a fresh isolated database with the two probe quotes the script expects. A first attempt on my own 3-quote data failed at the `two` search step because the script is data-dependent; that was the data, not the app.

What `store-browser.mjs` checks: first load, exact query string, bare array, case-insensitive author and text search, no-match state, clear, **no extra list GET while searching**, tab title count, refresh keeps cards and disables the button, failed refresh shows the banner and keeps cards, body never shown, Try again clears it, initial failure then retry, Back from detail shows the held list at once with the search kept and **one** revalidating GET, create during a held refresh ends with the new quote and the older held response not overwriting it.

Failures were forced with `page.route` (500 responses). They are controlled tests of the Angular code, **not observations of a live API defect**.

## 6. Not verified (do not read as passing)

* Manual browser verification was done later by Kavin (see section 8 and [MANUAL-TESTING.md](MANUAL-TESTING.md)); some rows are PARTIAL or PENDING there.
* Firefox, Safari, touch devices, screen readers.
* The refresh banner's visual design and contrast were not run through axe in the failure state (axe ran on the normal list in `routing-browser.mjs`). Colours reuse existing tokens (`--danger` on `--tangerine-soft`); this is not a measured contrast result.
* Backend tests, GitHub CI.
* Angular MCP tools: not available in this session, not used.

## 7. After the independent review (final numbers, local)

Details: [AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md).

| Check | Result |
|---|---|
| RED (new malformed-response tests on the unfixed store) | 19 failed, 39 passed (58) |
| GREEN after `quote-list-response.ts` | 58 passed; 61 passed after 3 more review tests |
| Full suite `npx ng test --watch=false` | **21 files, 532 tests passed**, 12.42 s (507 before the review; +25: 22 malformed-response + 3 review tests; none removed) |
| `quotes-store.spec.ts` | 61 tests |
| `npx ng build --configuration production` | success, no warnings, initial total 278.91 kB (77.39 kB transfer) |
| `e2e/store-browser.mjs` | **34/34** (adds 8 SIMULATED malformed-response checks, incl. axe on the banner state) |
| `e2e/routing-browser.mjs` | **39/39** (fresh isolated DB with its two probe quotes) |
| Mutation: item validation removed | 20 failed, 41 passed (killed); restored and diffed |
| `git diff --check HEAD` | no whitespace errors |
| Manual browser verification | done afterwards by Kavin, see section 8 |

The malformed bodies are simulated (HttpTestingController and `page.route`). The real backend sends only `{ id, author, text }`.

## 8. Final quality gate before the pull request (local, 2026-12-24)

Run after Kavin's manual verification, on the exact files that are committed. GitHub CI results are on the pull request.

| Check | Result |
|---|---|
| `npx ng test --watch=false` | **21 files, 532 tests passed**, 12.31 s |
| `npx ng build --configuration production` | success, no warnings or errors, initial total 278.91 kB (77.39 kB transfer) |
| `e2e/store-browser.mjs` (isolated API on 5199, UI on 4201, empty database) | **34/34** |
| `e2e/routing-browser.mjs` (fresh isolated database with its two probe quotes) | **39/39** |
| Mutation: `switchMap` replaced by `mergeMap` in `quotes-store.ts` | **5 failed, 56 passed (61)**; file restored and diffed, then 61/61 pass |
| Runtime validation regression tests | included in the 61 store tests (RED 19 failed / 39 passed before the fix, GREEN 58 then 61 passed; see AGENT-REVIEW-AND-FIXES.md) |
| Manual browser verification | done by Kavin: [MANUAL-TESTING.md](MANUAL-TESTING.md), 20 screenshots in [evidence/manual/](evidence/manual/README.md) |

The automated runs used isolated ports and databases (5199 and 4201) and did not touch Kavin's own servers on 4200 and 5171.
The refresh and malformed-response failures in `store-browser.mjs` are forced with `page.route`; they are simulated, not real backend defects.
Manual M11 (three slow refreshes) shows sequential requests only. Cancellation and stale-response safety come from the deterministic tests and the mutation row above.
