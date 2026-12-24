# Independent review and corrections: Day 16 Piece 1

Everything here is **local**. No CI run exists. Nothing is committed or pushed.

## 1. Review direction (from Kavin)

Kavin asked for a strict, read-only PR review of the Day 16 changes (including untracked files), with priority on any
agent-introduced mistake around `GET /api/quotes/{id}` and the numeric `id`, and a reconciliation of the manual evidence.
After reading the review, Kavin **approved** two corrections (B1 and A1) and evidence housekeeping. Kavin did **not**
discover a live API mismatch; the review found an untested frontend assumption (A1) and a UI defect (B1).

## 2. Real API contract (unchanged)

* `GET /api/quotes?page=1&size=20` and `GET /api/quotes/{id}`: both anonymous. Fields `id`, `author`, `text`.
* `id` is a C# `int`, valid range 1 to 2147483647; anything else is an empty 404.
* Real response observed by Kavin for `/quotes/2` (screenshot 06): `{"id":2,"author":"Kavin","text":"Practice make a man perfect"}`.
  The real API returned the id that was requested. **The mismatch described below was never observed from the real API.**

## 3. B1: Quotes link marked current on detail pages (confirmed defect)

* **Original** (`app/app.html`): `<a routerLink="/quotes" routerLinkActive="active" ariaCurrentWhenActive="page">Quotes</a>`
* **Root cause**: `routerLinkActive` matches by URL prefix, so `/quotes` is "active" for `/quotes/1`. A screen reader then
  announces "current page" on the Quotes link while the user is on one quote. The screenshots 03 and 06 show the
  underline. The existing test only checked `/quotes`.
* **Fix**: `[routerLinkActiveOptions]="listLinkMatch"` with
  `{ paths: 'exact', queryParams: 'ignored', fragment: 'ignored', matrixParams: 'ignored' }` (in `app/app.ts`). The
  shorthand `{ exact: true }` was deliberately **not** used because it also requires equal query params, which would
  un-mark `/quotes?size=5`, a URL the app really accepts in development (`dev-paging`).
* **Tests** (`app.spec.ts`, 9 new): detail routes `/quotes/1`, `/quotes/2`, `/quotes/2147483647`, `/quotes/abc` have no
  `aria-current` and no `.active`; `/quotes` has exactly one `aria-current="page"` on "Quotes"; `/quotes?size=5`,
  `/quotes?page=2&size=5`, `/quotes#top` stay current; list -> detail -> list follows the route.

## 4. A1: response id was trusted (untested assumption, not an observed backend defect)

* **Original** (`app/quotes/quote-detail-page.ts`):
  ```ts
  return this.quotes.getQuoteById(id).pipe(
    map((quote): QuoteDetailState => ({ kind: 'success', quote })),
  ```
  and the template printed `s.quote.id`, `s.quote.text`, `s.quote.author` from the response.
* **Root cause**: the page requested id N (from the URL) but displayed whatever came back. If a 200 for
  `/quotes/2` ever carried `{id:1,...}`, the page would show quote #1 under the URL `/quotes/2`, with a tab title saying
  "Quote #2" (the title comes from the route). The pre-Day-16 side panel trusted the response the same way, so this is
  not a regression, but it was an assumption the tests never examined.
* **Controlled reproduction**: navigate to `/quotes/2`, expect `GET /api/quotes/2`, flush a controlled HTTP 200
  `{id:1, author:"Kavin", text:"Wrong quote"}` through Angular's `HttpTestingController`. Before the fix the page
  rendered `Quote by Kavin / “Wrong quote / Kavin / Quote #1` (RED output below).
* **Fix** (minimum): compare `quote.id` with the validated numeric route id.
  ```ts
  map((quote): QuoteDetailState =>
    quote.id === id
      ? { kind: 'success', quote }
      : { kind: 'error', id, message: MISMATCH_MESSAGE },
  ),
  ```
  with `MISMATCH_MESSAGE = 'The Quotes API sent back a different quote than the one you asked for. Please try again.'`
* **Decisions**: it reuses the existing `error` state, so the **Try again** button and its behaviour are unchanged. It is
  **not** `not-found` (the API did not say the quote is missing). The HTTP layer is untouched, and the retry interceptor
  only retries failed GETs, so a successful 200 is never retried automatically. The message names no field values, ids,
  status codes or backend text.
* **Tests** (`quote-detail-page.spec.ts`, 8 new `contract_*`): matching id succeeds; mismatch shows the friendly error;
  wrong content, wrong id and a `view-transition-name` are never in the DOM; not shown as "Quote not found"; no second
  request; no extra backend fields in the DOM; Try again with a correct response succeeds; after a mismatch a route
  change to another id loads normally. Existing tests still cover 404 handling, 0 requests for invalid ids, and
  `switchMap` cancellation; they pass unchanged.

## 5. RED: new tests against the old code

Command: `npx ng test --watch=false --include src/app/app.spec.ts --include src/app/quotes/quote-detail-page.spec.ts`
(captured before any production change):

```
 ❯ src/app/app.spec.ts (17 tests | 5 failed)
     × nav_OnDetailRoute_/quotes/1_QuotesIsNotMarkedCurrent
     × nav_OnDetailRoute_/quotes/2_QuotesIsNotMarkedCurrent
     × nav_OnDetailRoute_/quotes/2147483647_QuotesIsNotMarkedCurrent
     × nav_OnDetailRoute_/quotes/abc_QuotesIsNotMarkedCurrent
     × nav_ListThenDetailThenBack_CurrentMarkFollowsTheRoute
 ❯ src/app/quotes/quote-detail-page.spec.ts (40 tests | 3 failed)
     × contract_MismatchedResponseId_ShowsFriendlyErrorNotTheQuote
     × contract_MismatchedResponseId_NeverRendersTheWrongQuoteContent
     × contract_RetryAfterMismatch_WithCorrectResponse_Succeeds
 Test Files  2 failed (2)
      Tests  8 failed | 49 passed (57)
```

Failure messages (verbatim extracts):

```
nav_OnDetailRoute_/quotes/1_QuotesIsNotMarkedCurrent
AssertionError: expected [ …(1) ] to deeply equal []

contract_MismatchedResponseId_ShowsFriendlyErrorNotTheQuote
AssertionError: expected <article …(3)>…(5)</article> to be null      (the .detail article for "Wrong quote" was rendered)

contract_MismatchedResponseId_NeverRendersTheWrongQuoteContent
AssertionError: expected ' All quotes Quote by Kavin“Wrong quot…' not to contain 'Wrong quote'
Received: " All quotes Quote by Kavin“Wrong quoteKavinQuote #1"

contract_RetryAfterMismatch_WithCorrectResponse_Succeeds
TypeError: Cannot read properties of null (reading 'click')       (no Try again button existed)
```

Honest note: 9 of the 17 new tests passed even before the fix. Four nav tests pin behaviour that was already right
(the list is current; `/quotes?size=5`, `/quotes?page=2&size=5` and `/quotes#top` stay current). Five contract tests
(matching id, "not treated as not-found", "not retried", "no raw backend details", route change after a mismatch) pass on
the old code because it rendered the quote instead of an error. They are guards against a wrong implementation of the
fix, and mutant M10 below shows one of them doing that. The 8 failing tests are the ones that prove the defects.

## 6. GREEN: after the fix

```
 Test Files  2 passed (2)
      Tests  57 passed (57)
```

Full suite: `Test Files 20 passed (20)`, `Tests 475 passed (475)`, 11.94 s (was 458; 458 + 9 + 8 = 475).
Production build: success, no warnings, initial total 278.91 kB (77.43 kB transfer).
Prettier clean on the edited files.

Mutation checks on the corrections (each applied, the two spec files run, then restored):

| # | Mutation | Result |
|---|---|---|
| M8 | response-id comparison replaced by `true` | 3 failed (killed) |
| M9 | `routerLinkActiveOptions` removed | 5 failed (killed) |
| M10 | mismatch reported as `not-found` instead of `error` | 3 failed (killed) |

(My first attempt at M8 used a `sed` pattern that did not match the prettier-formatted line, so nothing was mutated and
all 57 passed; I noticed, checked the line, and re-ran with a correct pattern.)

## 7. Real API verification versus simulated contract mismatch

| | Real API | Simulated |
|---|---|---|
| What | Kavin's browser (screenshot 06) and the earlier isolated-API probe: `/api/quotes/2` returned `id: 2` | Angular `HttpTestingController` flushes `{id:1,...}` for `/api/quotes/2`; and, in real Chrome, an interception of that one request by the test tool |
| Proves | The live backend currently honours the requested id | The page cannot display a quote that the URL did not ask for |
| Does not prove | That the backend can never return another id | Anything about the backend |

## 8. Why the correction is useful

* The URL, the tab title and the content can no longer disagree, even if a proxy, cache or future backend change
  returned the wrong body with a 200.
* The failure is visible and recoverable (Try again) instead of silently showing the wrong text.
* It costs one comparison and reuses the existing error state.

## 9. Additional review: Back button, scroll position and search state

Automated Chrome probe (a scratch Playwright script, not added to the repository), isolated API with 20 quotes:

* Open a card from the list, press Back: **scroll position, search text ("Grace"), card count (10 of 20) restored**, no
  loading skeleton, and exactly one revalidating `GET /api/quotes?page=1&size=20`.
* Some runs reported a restored position of 629 instead of 982. Investigation (a click-time `scrollY` capture) showed the
  page was **already at 629** when the click happened (Playwright's click scrolled the page), and Angular restored exactly
  that. This was a probe artifact, not an app defect. With reduced motion the artifact never appeared.
* No change made. Limits: headless Chrome only; not checked by hand; Firefox/Safari untested.

## 10. Other things found while doing this

* **README code samples were corrupt in the first version** (an extra first letter, such as `iimport` and `eexport`, on
  six samples), although an earlier note claimed they matched the sources. They were regenerated from the source files
  and compared programmatically: all six identical.
* The evidence housekeeping is described in `evidence/manual/README.md`.

## 11. Not done / still open

Manual rows 1, 4, 8, 9, 10, 11, 14 to 19 are PENDING; rows 2, 6, 12, 13, 20 are PARTIAL (see MANUAL-TESTING.md). Firefox
and Safari are untested. "What I learned" in README.md is for Kavin to write.
