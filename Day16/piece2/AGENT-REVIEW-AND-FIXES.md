# Day 16 Piece 2: independent review and targeted correction

All results in this file are **local** (Windows, Chrome, Node 24). GitHub CI results are reported on the pull request, not here.

## 1. Review direction (from Kavin)

Kavin reviewed the first implementation and flagged an untested contract assumption: `quotes-store.ts` checked only
`Array.isArray(response)`, while `filteredQuotes` assumes every item has string `author` and `text`. Asked: can malformed
items enter *successful* state and break filtering or rendering? Reproduce with failing tests first, fix minimally, then
review 12 further areas and fix only confirmed in-scope defects.

## 2. Original implementation and its assumption

`quotes-store.ts` (first version, `map` step of the request pipeline):

```ts
map((body): LoadOutcome =>
  Array.isArray(body)
    ? { ok: true, quotes: body }
    : { ok: false, message: UNEXPECTED_RESPONSE_MESSAGE },
),
```

Assumption: "a 200 with an array is a list of `Quote`". My first report even listed this under limitations ("checks
'is an array', not the item shape") but I had **not tested** it. That was the gap.

## 3. Actual Week-1 contract (from source)

`QuotesApi/Models/QuoteResponse.cs`:

```csharp
public sealed record QuoteResponse(int Id, string Author, string Text)
```

JSON field names: `id` (number, C# `int`), `author` (string), `text` (string). `IsDeleted` is not exposed. The route is
`/api/quotes/{id:int}`, so valid ids are `1..2147483647` (`MAX_QUOTE_ID` in `quote-id.ts`, reused). Live probe:
[evidence/contract/live-api-probe.txt](evidence/contract/live-api-probe.txt).

## 4. Why a TypeScript generic does not validate JSON

`this.http.get<Quote[]>(url)` only *tells the compiler* what to expect. Generics are erased at compile time, and
`HttpClient` runs `JSON.parse` and returns whatever it got, typed as `Quote[]`. There is no runtime check anywhere, so
`{ authorName: 'Kavin' }` is delivered as a "`Quote`" and `q.author.toLowerCase()` throws
`TypeError: Cannot read properties of undefined (reading 'toLowerCase')` at the first search.

## 5. Controlled malformed response and root cause

Controlled with Angular's `HttpTestingController` (HTTP **200**), for example:

```json
[ { "id": 1, "authorName": "Kavin", "text": "Wrong contract" } ]
```

Root cause: the store's trust boundary (the HTTP response) validated the container but not its items, so malformed
items became `_quotes` state with `status() === 'success'`, and `filteredQuotes` (a `computed`) threw on search.

**Simulated vs actual:** the real backend cannot send this body: `QuoteResponse` has exactly `id`, `author`, `text`. No
live incident occurred and none is claimed. These are tests of how the Angular app behaves if the contract changes (a
future backend change, a proxy or CDN returning other JSON, a wrong environment).

## 6. RED: actual results before the fix

New tests in `quotes-store.spec.ts`, describe `QuotesStore with malformed HTTP 200 responses`, run against the unchanged
store with `npx ng test --watch=false --include=src/app/quotes/quotes-store.spec.ts`.
Raw output: [evidence/automated/red-malformed-before-fix.txt](evidence/automated/red-malformed-before-fix.txt).

**Result: 19 failed, 39 passed (58)** (36 existing + 22 new; 19 of the 22 new failed).

Failed before the fix (expected: `status()` is `error`, no quotes held, friendly message, not "404"; observed: `success`
with the malformed item held):

* `load_ItemWith_missing author (renamed authorName)_IsControlledErrorNotSuccess`
* `load_ItemWith_missing text_...`, `..._null author_...`, `..._numeric text_...`
* `load_ItemWith_missing id_...`, `..._string id_...`, `..._zero id_...`, `..._negative id_...`, `..._fractional id_...`, `..._id above Int32_...`, `..._NaN-like id (null)_...`
* `load_ItemWith_null array element_...`, `..._primitive array element_...`
* `load_MixedValidAndMalformed_RejectsTheWholeResponse`
* `setSearchTerm_AfterMalformedResponse_DoesNotThrow`: **observed `TypeError: Cannot read properties of undefined (reading 'toLowerCase')`** thrown by `filteredQuotes()`. This confirms the reviewer's suspicion.
* `refresh_MalformedResponse_KeepsThePreviousValidList`: observed the list **replaced** by the malformed item
* `refresh_MalformedAfterEmptyResult_KeepsTheEmptyList`
* `retry_ValidDataAfterMalformedInitialResponse_Recovers`: observed `success` instead of `error` after the malformed answer
* `load_ValidQuoteWithExtraFields_IsAcceptedAndHarmlessFieldsAreNotExposed`: extra fields were passed through unfiltered (this one expresses the new "store holds only `{id, author, text}`" rule, so failing first is expected)

Passed before the fix (these pin behaviour that must not regress): `load_EmptyArray_RemainsASuccessfulEmptyState`,
`load_EmptyStringAuthorAndText_AreStillStrings`, `load_MalformedResponse_IsNotRetriedAutomatically` (a 200 never enters
the retry interceptor, which only repeats failed GETs).

A first RED run reported 22 failures; 3 were collateral (my retry test threw before flushing, leaving an open request
that broke the next tests). I restructured that test (flush first, assert after) and re-ran; the 19 above are the
real result.

## 7. Minimum correction

New file `quote-list-response.ts` (a small type guard at the response boundary) and a 3-line change in the store's `map`.

Before/after of the store step:

```ts
// before
map((body): LoadOutcome =>
  Array.isArray(body) ? { ok: true, quotes: body } : { ok: false, message: UNEXPECTED_RESPONSE_MESSAGE },
),

// after
map((body): LoadOutcome => {
  const quotes = parseQuoteList(body);
  return quotes === null
    ? { ok: false, message: UNEXPECTED_RESPONSE_MESSAGE }
    : { ok: true, quotes };
}),
```

Final `quote-list-response.ts` (exact):

```ts
import { MAX_QUOTE_ID } from './quote-id';
import { Quote } from './quote.model';

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

// HttpClient.get<Quote[]>() is a compile-time promise only: generics are erased, so a 200 body
// of any shape is handed over as "Quote[]". This is the runtime check at that boundary.
// QuoteResponse on the backend is { int Id, string Author, string Text }, and ids are database
// generated (1..Int32.MaxValue). Extra fields are ignored and not copied.
function toQuote(item: unknown): Quote | null {
  if (!isRecord(item)) {
    return null;
  }
  const { id, author, text } = item;
  if (
    typeof id !== 'number' ||
    !Number.isInteger(id) ||
    id < 1 ||
    id > MAX_QUOTE_ID ||
    typeof author !== 'string' ||
    typeof text !== 'string'
  ) {
    return null;
  }
  return Object.freeze({ id, author, text });
}

// All or nothing: one bad item rejects the whole response, because a partly trusted list could
// hide that the contract changed. Returns null for "not the documented contract"; an empty array
// is valid. Nothing is defaulted (a missing author is never turned into '').
export function parseQuoteList(body: unknown): readonly Quote[] | null {
  if (!Array.isArray(body)) {
    return null;
  }
  const quotes: Quote[] = [];
  for (const item of body) {
    const quote = toQuote(item);
    if (quote === null) {
      return null;
    }
    quotes.push(quote);
  }
  return Object.freeze(quotes);
}
```

How each requirement is met:

| Requirement | How |
|---|---|
| Validate array and every item | `Array.isArray`, then `toQuote` per item |
| id in backend range | integer, `1..MAX_QUOTE_ID` (2147483647) |
| author and text are strings | `typeof === 'string'` (empty strings allowed: they are strings) |
| Empty array is success | no items, returns a frozen `[]` (never `null`) |
| Extra fields allowed | ignored, not copied |
| No silent defaults | a missing value rejects, never becomes `''` |
| Components never see invalid objects | only the parser's output reaches `_quotes` |
| Controlled error | existing `UNEXPECTED_RESPONSE_MESSAGE` path, no throw, not mapped to 404 |
| Previous data kept on refresh | the error path never touches `_quotes` |
| Retry/recovery | unchanged `retry()` |
| No automatic retry of a bad 200 | the retry interceptor only handles failed GETs; test `load_MalformedResponse_IsNotRetriedAutomatically` |
| Interceptors, deps, backend | untouched |

Design choices: **all or nothing** (one bad item rejects the list, because a partly trusted list can hide a contract
change); the parser **copies** `{id, author, text}` into new objects, so unknown fields never reach components.

## 8. GREEN: actual results after the fix

| Run | Result |
|---|---|
| `quotes-store.spec.ts` after the parser | 58 passed (58) |
| same file after adding 3 more review tests | **61 passed (61)** |
| Full suite `npx ng test --watch=false` | **21 files, 532 tests passed**, 12.42 s (was 507) |
| `npx ng build --configuration production` | success, no warnings, initial total **278.91 kB** (77.39 kB transfer) |
| `e2e/store-browser.mjs` (real isolated API + Chrome) | **34/34** (26 earlier + 8 new simulated checks F1 to F8) |
| `e2e/routing-browser.mjs` (existing Piece 1 run) | **39/39** |
| `git diff --check HEAD` | no whitespace errors (the RED log had trailing spaces from terminal output; stripped) |

Test count: 507 to 532 = +25: 22 malformed-response tests + 3 review tests (below). No test removed or weakened in this round.

## 9. Mutation check

Mutant: in `quote-list-response.ts`, item validation removed (`quotes.push(item as Quote)` instead of calling `toQuote`).
Output: [evidence/automated/mutation-item-validation.txt](evidence/automated/mutation-item-validation.txt).
**Result: 20 failed, 41 passed (61).** Killed by the 13 per-item tests, mixed-array, search-does-not-throw, refresh-keeps-list,
refresh-after-empty, retry-recovery, extra-fields and frozen-list tests. The original file was restored and compared
with `diff` (identical). Earlier `switchMap`-to-`mergeMap` mutant (previous round): 5 killed; not re-run.

## 10. Simulated browser evidence (labelled SIMULATED)

`e2e/store-browser.mjs` scenario F uses Playwright `page.route` to answer `GET /api/quotes?...` with a **200** and the
malformed body, in the real Angular dev build in Chrome, with real API data behind the "recover" steps:

* F1 first load shows the friendly error and no cards; F2 not shown as 404 and **one** request only (no retry)
* F3 typing a search raises no page error; F4 Try again with real data recovers
* F5 malformed refresh keeps all valid cards and shows the banner; F6 searching that preserved list works
* F7 **axe: no violations** with the banner visible; F8 Try again clears the banner

Screenshot: `evidence/automated/automated-simulated-refresh-banner.png` (automated, simulated; not manual evidence).

## 11. Additional independent review (12 areas)

| # | Area | Finding | Action |
|---|---|---|---|
| 1 | Empty response vs uninitialised store | `_quotes` is `null` before the first answer and `[]` after an empty one; `hasLoaded` / `isEmpty` use that. Tested. | none |
| 2 | Empty vs zero matches | `isEmpty` and `hasNoMatches` are distinct and mutually exclusive. Tested. | none |
| 3 | Failed refresh after a successful empty result | worked (empty state + banner) but untested for an HTTP error | **test added** `refresh_HttpFailureAfterSuccessfulEmptyResult_...` |
| 4 | Cancelled requests changing loading/error | structural via `switchMap`; tested with non-cancelling sources; mutation killed 5 | none |
| 5 | Search change during a refresh | worked, untested | **test added** `setSearchTerm_WhileRefreshPending_...` |
| 6 | Page/size cache consistency | held list dropped on any page/size change; same paging is kept; tested | none |
| 7 | Store lifetime after navigation | root service; request outlives the page by design; next `load()` supersedes it | documented decision |
| 8 | Duplicate requests when returning from detail | exactly one revalidating GET (`expectOne` in the router-harness test; browser check D3) | none |
| 9 | POST succeeds, list refresh fails | list from before the create stays, banner shown, quote stays created; covered by `quote-create.spec.ts` | none |
| 10 | Readonly signals vs mutation of contents | **real gap**: `readonly` and `asReadonly()` are compile-time only. The array and items were plain mutable objects shared with every reader. | **fixed**: parser output is `Object.freeze`d (list and each item; items are flat so shallow is enough). Test added. Defence in depth, not a reported bug. |
| 11 | Banner accessibility | `role="alert"` is announced when it appears; axe has no violations in that state (simulated run); colours reuse tokens (`--danger` on `--tangerine-soft`, about 6.6:1 by my hand calculation, not an axe measurement). **Limitation:** clicking Try again removes the banner, so keyboard focus falls back to the page. The first-load error state behaves the same. | not changed (focus management would be a new UI behaviour); listed under limitations |
| 12 | Tests removed from the old implementation | each has a named replacement (VERIFICATION.md section 2); nothing weakened | none |

Intentional decisions (not defects): refresh keeps the list; failed refresh uses a banner; all-or-nothing validation;
a request in flight when leaving the page is not cancelled.

## 12. Remaining limitations

* Validation proves the documented shape and id range, not business rules (author length, text content).
* All-or-nothing means one bad row hides all good rows. Deliberate, because it signals a contract change.
* The detail page and the create response are not covered by this parser (out of scope: only the list feeds the store). `QuotesService.createQuote` and `getQuoteById` still rely on the generic type; the detail page already checks the response id against the requested id (Piece 1).
* Banner focus is lost on Try again (see 11.11).
* Manual browser checks were done afterwards by Kavin and are recorded in [MANUAL-TESTING.md](MANUAL-TESTING.md). Malformed responses were **not** tried by hand; they are covered only by the simulated tests and the simulated browser run in section 10.

## 13. Final store source

`Day13/piece1/quotes-ui/src/app/quotes/quotes-store.ts` (exact):

```ts
import { Injectable, computed, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Subject, catchError, map, of, switchMap, tap } from 'rxjs';
import { toApiError } from '../http/api-error';
import { DEFAULT_PAGING, Paging } from './dev-paging';
import { parseQuoteList } from './quote-list-response';
import { Quote } from './quote.model';
import { QuotesService } from './quotes.service';

export type LoadStatus = 'loading' | 'success' | 'error';

// Shown when the API answers 2xx with something other than the documented bare array of quotes.
const UNEXPECTED_RESPONSE_MESSAGE = 'The Quotes API sent an unexpected response. Please try again.';

type LoadOutcome =
  | { readonly ok: true; readonly quotes: readonly Quote[] }
  | { readonly ok: false; readonly message: string };

// The one owner of the quotes list state. It is a root service, so it outlives the list page:
// opening a quote destroys the page, and Back creates a new one that starts from what is held
// here (list and search term) and then revalidates. The server stays the source of truth: every
// visit asks the API again, and a response always replaces the held list wholesale.
//
// Components only read. Every signal below is private and writable; the public ones are
// read-only views, so the only way to change state is through the methods.
@Injectable({ providedIn: 'root' })
export class QuotesStore {
  private readonly quotesService = inject(QuotesService);

  // null = nothing loaded yet for the current paging. An empty array is a real, loaded answer.
  private readonly _quotes = signal<readonly Quote[] | null>(null);
  private readonly _searchTerm = signal('');
  private readonly _paging = signal<Paging>(DEFAULT_PAGING);
  private readonly _inFlight = signal(false);
  private readonly _error = signal<string | null>(null);

  readonly searchTerm = this._searchTerm.asReadonly();
  readonly paging = this._paging.asReadonly();
  readonly loading = this._inFlight.asReadonly();
  readonly errorMessage = computed(() => this._error() ?? '');

  readonly quotes = computed(() => this._quotes() ?? []);
  readonly hasLoaded = computed(() => this._quotes() !== null);

  readonly filteredQuotes = computed(() => {
    const term = this._searchTerm().trim().toLowerCase();
    const quotes = this.quotes();
    if (!term) {
      return quotes;
    }
    return quotes.filter(
      (q) => q.author.toLowerCase().includes(term) || q.text.toLowerCase().includes(term),
    );
  });

  // Counts of what is held for this page only. The API gives no total, so none is invented.
  readonly loadedCount = computed(() => this.quotes().length);
  readonly filteredCount = computed(() => this.filteredQuotes().length);

  readonly isInitialLoading = computed(() => this._inFlight() && !this.hasLoaded());
  readonly isRefreshing = computed(() => this._inFlight() && this.hasLoaded());
  readonly isInitialFailure = computed(() => this._error() !== null && !this.hasLoaded());
  // The previous list is kept on screen; only the refresh failed.
  readonly isRefreshFailure = computed(() => this._error() !== null && this.hasLoaded());

  readonly status = computed<LoadStatus>(() => {
    if (this.isInitialFailure()) {
      return 'error';
    }
    return this.hasLoaded() ? 'success' : 'loading';
  });
  readonly isEmpty = computed(() => this.hasLoaded() && this.loadedCount() === 0);
  readonly hasNoMatches = computed(
    () => this.loadedCount() > 0 && this.filteredCount() === 0 && this._searchTerm().trim() !== '',
  );

  // The list only when it is settled: not mid-refresh and not after a failed refresh. The create
  // form compares a new quote against it, so a stale list must never be offered.
  readonly settledQuotes = computed(() =>
    this.hasLoaded() && !this._inFlight() && this._error() === null ? this.quotes() : null,
  );

  // Every request goes through this subject. switchMap unsubscribes from the previous HTTP call,
  // so a slow, older response can never reach the handler below and overwrite a newer one.
  private readonly requests$ = new Subject<Paging>();

  constructor() {
    this.requests$
      .pipe(
        tap(() => {
          this._error.set(null);
          this._inFlight.set(true);
        }),
        switchMap((paging) =>
          this.quotesService.getQuotes(paging.page, paging.size).pipe(
            // The body is untrusted JSON: only a fully valid list may become state.
            map((body): LoadOutcome => {
              const quotes = parseQuoteList(body);
              return quotes === null
                ? { ok: false, message: UNEXPECTED_RESPONSE_MESSAGE }
                : { ok: true, quotes };
            }),
            catchError((error: unknown) =>
              of<LoadOutcome>({ ok: false, message: toApiError(error).userMessage }),
            ),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((outcome) => {
        this._inFlight.set(false);
        if (outcome.ok) {
          this._quotes.set(outcome.quotes);
        } else {
          this._error.set(outcome.message);
        }
      });
  }

  // Called each time the list page opens. Data held for the same page stays visible while the
  // API is asked again; data for a different page or size is dropped, because it would be
  // another page's quotes shown as this one's.
  load(paging: Paging = DEFAULT_PAGING): void {
    const current = this._paging();
    if (paging.page !== current.page || paging.size !== current.size) {
      this._quotes.set(null);
      this._paging.set(paging);
    }
    this.requests$.next(paging);
  }

  // Asks the API again for the current page, keeping the shown list until the answer arrives.
  refresh(): void {
    this.requests$.next(this._paging());
  }

  // Same request as refresh(); the separate name states the intent at the call site.
  retry(): void {
    this.refresh();
  }

  setSearchTerm(term: string): void {
    this._searchTerm.set(term);
  }

  clearSearch(): void {
    this._searchTerm.set('');
  }
}
```
