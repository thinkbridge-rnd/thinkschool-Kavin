# Day 16 Piece 2: signals-first state management

Branch `day16-piece2-signals-store`, based on `main` at `cfa66c2` (Piece 1 merged). Frontend: `Day13/piece1/quotes-ui`.
Results are labelled **local** (Windows, Chrome, Node 24) or **CI** (GitHub Actions). The pull request and its CI run are linked from the PR, not from this file.

## Objective

Move the quotes list state out of the component and the loosely-held `QuotesListState` into one signal-based store
service, keep the app's behaviour, and make refresh and failure behaviour reliable. No NgRx, no SignalStore, no new
dependency, no backend change.

## What changed

| File | Change |
|---|---|
| `src/app/quotes/quotes-store.ts` | **new**: `QuotesStore`, the single owner of list state |
| `src/app/quotes/quotes-list-state.ts` | **deleted** (replaced, not duplicated) |
| `src/app/quotes/quotes-explorer.ts` / `.html` / `.css` | reads the store; keeps title + animation; adds the refresh-failure banner |
| `src/app/quotes/quote-list-response.ts` | **new** (review fix): runtime validation of the list response |
| `src/app/quotes/quotes-store.spec.ts` | **new**: 61 tests (36 first round + 25 in the review round) |
| `src/app/quotes/quotes-explorer.spec.ts` | 9 tests removed or rewritten, 5 added (see VERIFICATION.md) |
| `src/app/quotes/quote-create.spec.ts` | 1 assertion updated for the new refresh-failure behaviour |
| `e2e/store-browser.mjs` | **new**: automated real-API + Chrome run (not in `ng test`, not in CI) |
| `Day16/piece2/*` | this documentation and evidence |

Untouched: backend, `QuotesService`, interceptors, routes, guards, create forms, CI, `package.json`.

## Behaviour changes (deliberate)

1. **Refresh keeps the list.** Before, every refresh swapped the cards for the skeleton. Now the cards stay and the refresh button is disabled until the answer arrives.
2. **A failed refresh keeps the list** and shows an in-page banner ("Couldn't refresh quotes. Showing the last list loaded."). Before it replaced the list with the full-page error. A failed *first* load still shows the full-page error.
3. **Page/size are part of the state.** The held list is dropped if the page or size changes, so another page's quotes are never shown as this one's.
4. **A 2xx that is not the documented list** (not an array, or any item without an integer id 1..2147483647 and string author and text) is a controlled error instead of becoming "success" and throwing inside the search filter. Added after the independent review: [AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md).

Everything else (search rules, counts text, title, entrance animation, Back behaviour, interceptors, guards) is the same.

## Key points

* `signal()` private, `asReadonly()` / `computed()` public. The only way to change state is a method.
* One `Subject` + `switchMap` for latest-request-wins. Stale answers cannot reach any state.
* Search is local: no HTTP.
* Server stays authoritative: every visit and every create re-reads the list; nothing is inserted locally; no total is invented.

Details, source and the decision draft: [STATE-MANAGEMENT.md](STATE-MANAGEMENT.md).
Review round (RED/GREEN, mutation): [AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md). Evidence and counts: [VERIFICATION.md](VERIFICATION.md). Kavin's own browser checks: [MANUAL-TESTING.md](MANUAL-TESTING.md), screenshots in [evidence/manual/](evidence/manual/README.md).

## Verify locally

```powershell
cd C:\Users\Kavin\thinkschool-Kavin-day16-piece2\Day13\piece1\quotes-ui
npm ci
npx ng test --watch=false
npx ng build --configuration production
```

## Known limitations

* The store reads one page. There is no paging UI and no total, because the API has no total.
* Leaving the list page lets an open request finish into the store instead of cancelling it (a deliberate choice, see STATE-MANAGEMENT.md section 6).
* Validation covers shape and id range only, and is all-or-nothing (one bad item rejects the list). The detail and create responses are not parsed this way.
* Keyboard focus falls back to the page when Try again removes the refresh banner.
* The two-request overlap in a real browser is staged with a held `page.route`, not a naturally slow server.
* Angular MCP tools were **not available** in this session; none were used.

## Actual Week-1 API used

| Endpoint | Auth | Contract |
|---|---|---|
| `GET /api/quotes?page=1&size=20` | public | bare JSON array of `{ id: number, author: string, text: string }` (no wrapper, no total). Invalid `page`/`size` answers `400`. |
| `GET /api/quotes/{id}` | public | one `{ id, author, text }`; unknown id answers an empty `404` |
| `POST /api/quotes` | Bearer token | `201` + `Location`; `401` without a token |

Evidence: [evidence/contract/live-api-probe.txt](evidence/contract/live-api-probe.txt) (automated probe of an isolated API) and the
manual response in [evidence/manual/M1-response-bare-array.png](evidence/manual/M1-response-bare-array.png).

## Architecture decision (Kavin)

I chose signals and a service because my current Quotes Explorer manages one list with filtering, loading, refreshing and
error handling. I can understand and test these state changes without introducing another state management library.

I would move to SignalStore when multiple related features start repeating the same state management logic or need to
share synchronised quote entities across lists, details, favourites and collections.

I would consider full NgRx Store and Effects when multiple features require coordinated updates, optimistic writes,
rollback, conflict handling or traceable action history.

My threshold is the complexity of coordinating and testing state changes, rather than the number of components.
Reasoning and examples: [STATE-MANAGEMENT.md section 7](STATE-MANAGEMENT.md).

## Manual verification (done by Kavin, 2026-12-24)

Full table with statuses: [MANUAL-TESTING.md](MANUAL-TESTING.md). 20 screenshots: [evidence/manual/README.md](evidence/manual/README.md).

* `GET /api/quotes?page=1&size=20` returned HTTP 200 with a bare array of eight quotes; fields were `id`, `author`, `text`.
* Searching `kavin` returned one quote, `code` returned Linus Torvalds, and filtering made zero additional HTTP requests.
* `xyz837` returned zero matches ("No matching quotes"); clearing the search restored eight quotes.
* Slow refresh requests took about 10 s each; Kavin saw the refresh button spinning while the existing quotes stayed available.
* Offline refresh produced four failed GET attempts, the eight loaded quotes were preserved, and the recovery GET returned 200 in 26 ms.
* Blocked initial requests showed the dedicated error; Retry recovered with 200 in 21 ms. Six skeleton cards were visible while blocked requests were being retried.
* Search `kavin` was preserved after opening quote ID 8 and returning to the list.
* Creating a quote returned `POST 201` followed by `GET 200`; the loaded count went from eight to nine and `kavin` then matched two quotes.
* `GET /api/quotes?page=2&size=20` returned `[]` and the page showed "No quotes yet".
* Three slow refreshes completed successfully in about 10.03 s each. They ran **one after another**; this is not evidence of cancellation or overlap.
* The final public list showed nine quotes (visible UI only).

PARTIAL or PENDING rows (not claimed): double click on a disabled refresh, scroll restoration and no-skeleton on Back, search kept across a refresh, `/quotes/abc` and deep-link checks, malformed responses by hand.

## Concurrency and stale-response evidence (automated)

Not shown by hand. Shown by deterministic tests with a fake `QuotesService` whose responses arrive out of order, plus a mutation check:
`switchMap` replaced by `mergeMap` made 5 tests fail (31 passed of 36 at that time). See [VERIFICATION.md](VERIFICATION.md) section 4.

## A confirmed AI assumption and its correction

The first implementation (written by the AI agent) mapped the response with `Array.isArray(body) ? success : error`, assuming
"a 200 with an array is a list of quotes". TypeScript generics are erased at runtime, so `HttpClient.get<Quote[]>()` proves nothing about
the JSON. A malformed item (for example a missing `author`) became a *successful* state and then threw
`Cannot read properties of undefined (reading 'toLowerCase')` inside the search filter. Kavin's review found it; the correction
(`quote-list-response.ts`) was written test-first: **19 failed, 39 passed** before the fix, **58 passed** after; removing the item
validation again fails 20 tests. Details: [AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md).
The malformed bodies in those tests and the browser run are **simulated**; the real backend sends only `{ id, author, text }`.

## What breaks if the contract changes

See [STATE-MANAGEMENT.md section 8](STATE-MANAGEMENT.md). In short: a list wrapped in an object, a renamed `author`/`text`, or a non-numeric
`id` is rejected by `parseQuoteList` and shows the "unexpected response" error (or the refresh banner with the old list kept) instead of crashing.
Removing `switchMap` would let an older response overwrite a newer one.

## What I learned

I learned how Angular signals can manage application state through a service and how computed signals automatically update
filtered results and counts. I also understood why loading, refreshing, empty results and errors need separate handling.
Reviewing the generated implementation helped me understand that TypeScript types alone cannot guarantee the actual JSON
returned by an API.

## What would break this

If the backend changes the response from a bare array to an object, renames author or text, or changes the numeric id type,
the existing response validation and filtering behaviour will be affected. Removing request cancellation could allow older
responses to overwrite newer data.

## Not done here

* Firefox, Safari, touch devices and screen readers.
* Backend tests (the backend is untouched).
