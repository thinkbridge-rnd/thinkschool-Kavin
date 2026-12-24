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
