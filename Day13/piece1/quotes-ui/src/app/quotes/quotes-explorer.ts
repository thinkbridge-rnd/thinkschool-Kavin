import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { EMPTY, Observable, Subject, catchError, map, of, startWith, switchMap, tap } from 'rxjs';
import { DetailState, Quote } from './quote.model';
import { QuoteCreateHost } from './quote-create-host';
import { QuoteDetailPanel } from './quote-detail-panel';
import { QuotesService } from './quotes.service';

export type LoadStatus = 'loading' | 'success' | 'error';

// showLoading is false for an in-place revalidation, so the panel keeps its content
// instead of flashing a skeleton.
interface DetailRequest {
  readonly id: number;
  readonly showLoading: boolean;
}

const IDLE: DetailState = { kind: 'idle' };

export const PAGE = 1;
export const PAGE_SIZE = 20;
const BASE_TITLE = 'Quotes Explorer';

// Status-based messages only. The response body is never shown: it could hold internal details.
function describeError(error: unknown): string {
  if (error instanceof HttpErrorResponse) {
    if (error.status === 0) {
      return "Can't reach the Quotes API. Check that the backend is running, then try again.";
    }
    if (error.status >= 500) {
      return 'The Quotes API ran into a problem. Please try again in a moment.';
    }
    return `The request could not be completed (HTTP ${error.status}).`;
  }
  return 'Something went wrong while loading quotes. Please try again.';
}

function describeDetailError(error: unknown): { message: string; notFound: boolean } {
  if (error instanceof HttpErrorResponse && error.status === 404) {
    return { message: 'This quote no longer exists. It may have been removed.', notFound: true };
  }
  return { message: describeError(error), notFound: false };
}

@Component({
  selector: 'app-root',
  host: { '(document:keydown.escape)': 'closeDetail()' },
  imports: [QuoteCreateHost, QuoteDetailPanel],
  templateUrl: './quotes-explorer.html',
  styleUrl: './quotes-explorer.css',
})
export class QuotesExplorer {
  private readonly quotesService = inject(QuotesService);
  private readonly titleService = inject(Title);
  private readonly destroyRef = inject(DestroyRef);

  readonly quotes = signal<Quote[]>([]);
  readonly searchTerm = signal('');
  readonly status = signal<LoadStatus>('loading');
  readonly errorMessage = signal('');
  readonly skeletons = [1, 2, 3, 4, 5, 6];

  // Presentation only: the staggered entrance plays once, never again while searching.
  // Already done for users who prefer reduced motion, so cards never wait for an animation event.
  readonly introDone = signal(
    window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false,
  );

  readonly filteredQuotes = computed(() => {
    const term = this.searchTerm().trim().toLowerCase();
    const quotes = this.quotes();
    if (!term) {
      return quotes;
    }
    return quotes.filter(
      (q) => q.author.toLowerCase().includes(term) || q.text.toLowerCase().includes(term),
    );
  });

  // Detail panel state. Independent of the list: a detail failure never touches quotes/status.
  readonly selectedId = signal<number | null>(null);
  readonly detail = signal<DetailState>(IDLE);
  readonly panelOpen = computed(() => this.selectedId() !== null);
  // True from the moment an in-place revalidation is sent until its response (or cancellation).
  private readonly revalidating = signal(false);
  // Drives the panel's refresh spinner and the guard against repeated clicks.
  readonly refreshBusy = computed(
    () => this.status() === 'loading' || this.detail().kind === 'loading' || this.revalidating(),
  );

  // The card that opened the panel, so focus can return to it on close.
  private opener: HTMLElement | null = null;

  // Every selection (and close, as null) goes through this subject. switchMap unsubscribes from
  // the previous request, which cancels it at the HTTP layer, so only the latest selection can
  // ever write detail state. Errors become state values inside the inner stream, so the outer
  // stream survives a failure and later selections still work.
  private readonly select$ = new Subject<DetailRequest | null>();

  // Every load (initial, refresh, retry) goes through this subject. switchMap cancels the
  // in-flight request, so a slow stale response can never overwrite a newer one.
  private readonly load$ = new Subject<void>();

  constructor() {
    this.load$
      .pipe(
        startWith(undefined),
        tap(() => this.status.set('loading')),
        switchMap(() =>
          this.quotesService.getQuotes(PAGE, PAGE_SIZE).pipe(
            tap((quotes) => {
              this.quotes.set(quotes);
              this.status.set('success');
            }),
            catchError((error: unknown) => {
              this.errorMessage.set(describeError(error));
              this.status.set('error');
              return EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe();

    this.select$
      .pipe(
        switchMap((request): Observable<DetailState> => {
          if (request === null) {
            return of(IDLE);
          }
          const { id, showLoading } = request;
          const detail$ = this.quotesService.getQuoteById(id).pipe(
            map((quote): DetailState => ({ kind: 'success', quote })),
            catchError((error: unknown) =>
              of<DetailState>({ kind: 'error', id, ...describeDetailError(error) }),
            ),
          );
          return showLoading
            ? detail$.pipe(startWith<DetailState>({ kind: 'loading', id }))
            : detail$;
        }),
        takeUntilDestroyed(),
      )
      .subscribe((state) => {
        this.revalidating.set(false);
        this.detail.set(state);
      });

    // Side effect outside Angular's view: keep the browser tab title in sync.
    const originalTitle = this.titleService.getTitle();
    this.destroyRef.onDestroy(() => this.titleService.setTitle(originalTitle));
    effect(() => {
      const count = this.filteredQuotes().length;
      this.titleService.setTitle(`${BASE_TITLE} (${count})`);
    });
  }

  onSearch(event: Event): void {
    this.searchTerm.set((event.target as HTMLInputElement).value);
  }

  onIntroEnd(event: AnimationEvent): void {
    const grid = event.currentTarget as HTMLElement;
    if ((event.target as HTMLElement) === grid.lastElementChild) {
      this.introDone.set(true);
    }
  }

  clearSearch(): void {
    this.searchTerm.set('');
  }

  onCardClick(id: number, event: Event): void {
    const target = event.currentTarget;
    this.select(id, target instanceof HTMLElement ? target : undefined);
  }

  // Selecting the card that is already open (or loading) is a no-op; after a failure it retries.
  select(id: number, opener?: HTMLElement): void {
    if (opener) {
      this.opener = opener;
    }
    if (this.selectedId() === id && this.detail().kind !== 'error') {
      return;
    }
    this.request(id);
  }

  // Retry re-requests the currently selected quote, never a stale or different one.
  retryDetail(): void {
    const id = this.selectedId();
    if (id !== null) {
      this.request(id);
    }
  }

  private request(id: number): void {
    this.revalidating.set(false); // a newer selection supersedes any revalidation
    this.selectedId.set(id);
    this.detail.set({ kind: 'loading', id });
    this.select$.next({ id, showLoading: true });
  }

  // Clears selection and detail state; the null emission also cancels any pending request.
  closeDetail(): void {
    if (this.selectedId() === null) {
      return;
    }
    this.selectedId.set(null);
    this.revalidating.set(false);
    this.detail.set(IDLE);
    this.select$.next(null);
    const opener = this.opener;
    this.opener = null;
    if (opener?.isConnected) {
      opener.focus();
    }
  }

  // Refresh and retry share one path: reload the same page.
  // An explicit refresh also revalidates an open quote: the list cannot prove a quote was deleted
  // (it is paginated), so the only reliable check is asking the API for that id. A request that
  // is already loading is the latest by definition, so no duplicate is sent.
  reload(): void {
    this.load$.next();
    const id = this.selectedId();
    if (id !== null && this.detail().kind !== 'loading') {
      this.revalidating.set(true);
      this.select$.next({ id, showLoading: false });
    }
  }

  // Same coordinated refresh as the header button. Clicks while one is in flight are ignored,
  // so repeated clicking cannot cancel and re-send requests.
  refreshFromPanel(): void {
    if (!this.refreshBusy()) {
      this.reload();
    }
  }
}
