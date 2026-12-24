# Day 16 Piece 2: state management, signals first

## 1. Actual API contract (verified, not assumed)

Source: `QuotesApi/Extensions/QuoteEndpointExtensions.cs`, `Models/QuoteResponse.cs`. Live check against an isolated API:
[evidence/contract/live-api-probe.txt](evidence/contract/live-api-probe.txt).

| Call | Auth | Result |
|---|---|---|
| `GET /api/quotes?page=1&size=20` | none | `200`, **bare JSON array** of `{ id: number, author, text }`. No wrapper, no `totalCount`. |
| `GET /api/quotes` (no query) | none | server defaults are page 1, **size 10** (`size ?? 10` in the source; the 3-row probe cannot show it). The UI always sends both params. |
| `GET /api/quotes?size=101` (also `size=0`, `page=0`, `page=abc`) | none | `400` validation problem (the `?size=101` dev hook exercises it) |
| `GET /api/quotes/{id:int}` | none | `200` one `{ id, author, text }`, or empty-body `404` |
| `POST /api/quotes` body `{ author, text }` | **Bearer token, policy `can-edit-quotes`** | `201`, `Location: /api/quotes/{id}`, body `{ id, author, text }`. No token: `401`. Owner comes from the token, never the body. |

Consequences the store relies on:

* No total count exists, so none is shown. Counts are "loaded on this page" only.
* A new quote is not guaranteed to appear on page 1, so the UI never inserts it locally. It asks the API again.

## 2. State ownership: before and after

**Before (Piece 1 baseline)**

| Concern | Owner |
|---|---|
| `quotes`, `searchTerm` | `QuotesListState` (root service), two **public writable** signals |
| `status`, `errorMessage` | `QuotesExplorer` (component) |
| `filteredQuotes` | `QuotesExplorer` computed |
| request pipeline (`Subject` + `switchMap`) | `QuotesExplorer` constructor |

Issues found:

1. The component wrote the root service's signals directly (`this.quotes.set(...)`), so state ownership was split in two and any component could write it.
2. Every refresh set `status` to `loading`, which swapped the whole list for the skeleton even though good data was on screen. A failed refresh replaced the list with the full-page error.
3. `status` was initialised from `quotes().length`, an indirect way to ask "do I have data".
4. Page/size lived only in the component. The held list had no record of which page it belonged to.
5. The request pipeline died with the component, so its lifetime and the data's lifetime did not match.

**After**

| Concern | Owner |
|---|---|
| everything above | `QuotesStore` (root service). Private writable signals, public read-only views, one request pipeline |
| tab title, entrance animation (`introDone`), search input events | `QuotesExplorer` (presentation only) |
| HTTP | `QuotesService` (unchanged) |

`QuotesListState` was deleted (not kept as a second store). The store is one source of truth: `_quotes` is `null` until the first answer, so "have data" needs no second flag.

## 3. The store (exact source)

File: `Day13/piece1/quotes-ui/src/app/quotes/quotes-store.ts`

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

### Response boundary

The store never trusts the response body. `parseQuoteList()` (`quote-list-response.ts`, below) accepts only a bare array whose every item is `{ id: integer 1..2147483647, author: string, text: string }` and returns new frozen objects. Anything else is a controlled "unexpected response" error (see AGENT-REVIEW-AND-FIXES.md).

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

### Public surface

| Kind | Members |
|---|---|
| Read-only state | `quotes`, `searchTerm`, `paging`, `loading`, `errorMessage`, `hasLoaded` |
| Derived (`computed`) | `filteredQuotes`, `loadedCount`, `filteredCount`, `isInitialLoading`, `isRefreshing`, `isInitialFailure`, `isRefreshFailure`, `status`, `isEmpty`, `hasNoMatches`, `settledQuotes` |
| Actions | `load(paging?)`, `refresh()`, `retry()`, `setSearchTerm()`, `clearSearch()` |

Refresh after creation is `refresh()`: the page calls it from `(created)`.

## 4. Component integration

File: `Day13/piece1/quotes-ui/src/app/quotes/quotes-explorer.ts` (whole file, exact)

```ts
import { Component, DestroyRef, effect, inject, isDevMode, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { resolvePaging } from './dev-paging';
import { QuoteCreateHost } from './quote-create-host';
import { QuotesStore } from './quotes-store';

const BASE_TITLE = 'Quotes Explorer';

// The public quotes list (route /quotes). Each card links to the protected detail route.
// All list state lives in QuotesStore; this component only reads it, forwards user actions, and
// owns what is purely presentation: the tab title and the entrance animation.
@Component({
  selector: 'app-quotes-explorer',
  imports: [QuoteCreateHost, RouterLink],
  templateUrl: './quotes-explorer.html',
  styleUrl: './quotes-explorer.css',
})
export class QuotesExplorer {
  private readonly store = inject(QuotesStore);
  private readonly titleService = inject(Title);
  private readonly destroyRef = inject(DestroyRef);
  private readonly paging = resolvePaging(window.location.search, isDevMode());

  // Read-only views of the store. Nothing here can write them.
  readonly quotes = this.store.quotes;
  readonly searchTerm = this.store.searchTerm;
  readonly filteredQuotes = this.store.filteredQuotes;
  readonly loadedCount = this.store.loadedCount;
  readonly filteredCount = this.store.filteredCount;
  readonly status = this.store.status;
  readonly loading = this.store.loading;
  readonly isRefreshFailure = this.store.isRefreshFailure;
  readonly isEmpty = this.store.isEmpty;
  readonly hasNoMatches = this.store.hasNoMatches;
  readonly errorMessage = this.store.errorMessage;
  readonly settledQuotes = this.store.settledQuotes;
  readonly skeletons = [1, 2, 3, 4, 5, 6];

  // Presentation only: the staggered entrance plays once, never again while searching.
  // Already done for users who prefer reduced motion, so cards never wait for an animation event.
  // Also done when returning with a held list, so Back does not replay the entrance.
  readonly introDone = signal(
    this.store.loadedCount() > 0 ||
      (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false),
  );

  constructor() {
    // Every visit asks the API again. A list held from a previous visit stays visible meanwhile.
    this.store.load(this.paging);

    // Side effect outside Angular's view: keep the browser tab title in sync.
    const originalTitle = this.titleService.getTitle();
    this.destroyRef.onDestroy(() => this.titleService.setTitle(originalTitle));
    effect(() => {
      this.titleService.setTitle(`${BASE_TITLE} (${this.filteredCount()})`);
    });
  }

  onSearch(event: Event): void {
    this.store.setSearchTerm((event.target as HTMLInputElement).value);
  }

  onIntroEnd(event: AnimationEvent): void {
    const grid = event.currentTarget as HTMLElement;
    if ((event.target as HTMLElement) === grid.lastElementChild) {
      this.introDone.set(true);
    }
  }

  clearSearch(): void {
    this.store.clearSearch();
  }

  reload(): void {
    this.store.refresh();
  }

  retry(): void {
    this.store.retry();
  }
}
```

Template changes: `status() === 'loading'` became `loading()` for the spinner, disabled state and `aria-busy`; counts use `loadedCount()` / `filteredCount()`; a `.refresh-failed` banner shows when `isRefreshFailure()`; the create host receives `settledQuotes()` instead of "quotes when status is success".

## 5. State transitions

| Event | `_quotes` | `_inFlight` | `_error` | What the user sees |
|---|---|---|---|---|
| first `load()` | `null` | true | null | skeleton |
| answer: array | the array | false | null | cards (or "No quotes yet" if `[]`) |
| answer: error, no data yet | `null` | false | message | full error state + Try again |
| `retry()` after that | `null` | true | null | skeleton again |
| `refresh()` with data | kept | true | null | cards stay, refresh button disabled |
| refresh answer: array | replaced | false | null | new cards |
| refresh answer: empty `[]` | `[]` | false | null | "No quotes yet" |
| refresh answer: error | kept | false | message | cards stay + `.refresh-failed` banner |
| `load()` same paging (Back) | kept | true | null | cards at once, quiet revalidation |
| `load()` other page/size | `null` | true | null | skeleton (old page's quotes are dropped) |
| `setSearchTerm()` | unchanged | unchanged | unchanged | filtered cards, **no HTTP** |
| 2xx but not the documented list (not an array, or any bad item) | unchanged | false | "unexpected response" | error state or banner |

## 6. Concurrency behaviour

* All requests go through one `Subject<Paging>`. `switchMap` unsubscribes from the previous HTTP call, which makes Angular's `HttpClient` abort the XHR. A cancelled call emits nothing, so it cannot write data, loading or error.
* `_inFlight` is set by the request side (`tap` before `switchMap`) and cleared only by an answer that reached the subscriber, so cancelling request A while B is pending never flips loading to false.
* The tests also feed answers from a source that does **not** honour cancellation (a plain `Subject`) to prove the guarantee is structural, not a side effect of `HttpClient` abort.
* The store is `providedIn: 'root'`, so the subscription lives as long as the injector (`takeUntilDestroyed()` with the root `DestroyRef`). Leaving the list page does **not** cancel an open request: it finishes into the store, and the next visit calls `load()`, which supersedes it.
* Search is a plain signal write. A term typed during a request is kept and applies to the data that arrives.

Manual browser observations that exercise these transitions (initial load, refresh keeps list, failed refresh banner, blocked initial load and retry, empty page, create then revalidate) are in [MANUAL-TESTING.md](MANUAL-TESTING.md). Stale-response and cancellation behaviour is proven by the automated tests in section 6, not by the manual run.

## 7. Architecture decision: signal service now, SignalStore or NgRx later

**Decision (Kavin):** I chose signals and a service because my current Quotes Explorer manages one list with filtering,
loading, refreshing and error handling. I can understand and test these state changes without introducing another state
management library.

I would move to **SignalStore** when multiple related features start repeating the same state management logic, or need
to share synchronised quote entities across lists, details, favourites and collections.

I would consider full **NgRx Store and Effects** when multiple features require coordinated updates, optimistic writes,
rollback, conflict handling or traceable action history.

**My threshold is the complexity of coordinating and testing state changes, rather than the number of components.**

The analysis below supports that decision (it was drafted before the decision and kept as the reasoning).

### Why `signal()` + `computed()` + a service is enough today

* There is **one** collection, held for **one** consumer (the list page), plus a read of "is this list settled" for the create form.
* Writes are not stored locally. Create goes to the server and the list is re-read, so there is no local write path to reconcile.
* The only concurrency is "latest read wins", and `switchMap` expresses that in one line.
* The whole model is about 145 lines, readable top to bottom, and the tests pin each transition. A framework would add concepts (stores, features, events, effects) without removing any code.

### When Angular SignalStore (`@ngrx/signals`) becomes appropriate

Reach for it when the **same shape of state** keeps being rebuilt by hand, not when the component count grows:

* A second or third list/detail feature needs the same `loading / error / data / refreshing` plumbing. `signalStore` + `withState` + `withComputed` + `withMethods` removes the copy-paste and gives one convention.
* You want normalised **entities** (`withEntities`): for example the list, the detail page and a "my quotes" view all showing quote `#7`, so an edit in one must appear in the others without each holding its own copy.
* You want state features composed (paging, selection, undo) rather than re-implemented per store.
* It is still signals and services. Adopting it is a refactor of `QuotesStore`, not a rewrite of the app.

### When full NgRx Store + Effects is justified

Only when you need what a single signals service cannot give you cheaply:

* **Optimistic updates with rollback.** If create/edit/delete were applied locally first and had to be reverted on a `409`/`500`, with several in flight, you need an action log or equivalent to undo correctly.
* **Concurrent writes** to the same entities from several places (list edit, detail edit, background sync) where ordering and conflict rules must be explicit and testable.
* **Cross-feature state** read and written by features that must not know about each other (current user's permissions, a global notification queue, an offline outbox).
* **Time-travel debugging, action-level audit or replay** are a real requirement, not a nice-to-have.
* Many developers need one enforced pattern and Redux DevTools to see "who changed this and why".

### Quotes Explorer examples

| Scenario | Signal service | SignalStore | NgRx Store + Effects |
|---|---|---|---|
| Page of quotes, search, refresh (today) | fits | no gain | overkill |
| Quote shown in list **and** detail **and** a favourites view, edits must show everywhere | strained: three copies | fits (`withEntities`) | fits |
| Edit quote with optimistic update, rollback on failure | possible for one screen | possible | fits when edits overlap |
| Two tabs/features writing quotes, conflict rules | weak | weak | fits |
| Permissions or notifications shared by unrelated features | a small root service is still fine | fine | only if audit/replay is needed |

The deciding questions are: how many places own a copy of the same entity, how many writes can be in flight at once, and whether a failed write must be rolled back. Component count alone says nothing.

## 8. What would break if the API contract changes

| Change | Effect | Where it shows |
|---|---|---|
| List becomes `{ items, totalCount }` | `parseQuoteList` rejects it: error state "unexpected response", no crash. Pagination UI would then be a new feature. | `quote-list-response.ts`; test `load_ItemsWrapperInsteadOfBareArray_IsRejectedAsUnexpectedResponse` |
| `id` becomes a string/GUID or leaves 1..Int32 | the list is rejected (id must be an integer in range); card links, `parseQuoteId` and the detail request assume a number too | `quote.model.ts`, `quote-id.ts`, template |
| Field renamed (`author`, `text`) or wrong type | rejected at the boundary: initial error, or banner with the previous list kept. (Before the review fix this threw in search.) | `quote-list-response.ts`; 13 per-item tests |
| Default `size` changes | none: the UI always sends `page` and `size` | `QuotesService.getQuotes` |
| Max `size` lowered below 20 | list answers `400`: initial failure state | store error path |
| `POST` stops requiring a token or changes its body | the create forms and `QuotesService.createQuote` break, the store does not (it only re-reads the list) | `quote-create*.ts` |
| Server starts ordering newest first | new quote would appear on page 1; the store needs no change since it never inserts locally | none |
