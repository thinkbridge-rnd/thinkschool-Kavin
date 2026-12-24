import { Component, DestroyRef, computed, effect, inject, isDevMode, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { EMPTY, Subject, catchError, startWith, switchMap, tap } from 'rxjs';
import { toApiError } from '../http/api-error';
import { resolvePaging } from './dev-paging';
import { QuoteCreateHost } from './quote-create-host';
import { QuotesListState } from './quotes-list-state';
import { QuotesService } from './quotes.service';

export type LoadStatus = 'loading' | 'success' | 'error';

const BASE_TITLE = 'Quotes Explorer';

// Messages come from the typed ApiError, which is built from the status only. The response body
// is never shown: it could hold internal details.
function describeError(error: unknown): string {
  return toApiError(error).userMessage;
}

// The public quotes list (route /quotes). Each card links to the protected detail route.
@Component({
  selector: 'app-quotes-explorer',
  imports: [QuoteCreateHost, RouterLink],
  templateUrl: './quotes-explorer.html',
  styleUrl: './quotes-explorer.css',
})
export class QuotesExplorer {
  private readonly quotesService = inject(QuotesService);
  private readonly titleService = inject(Title);
  private readonly destroyRef = inject(DestroyRef);
  private readonly listState = inject(QuotesListState);
  private readonly paging = resolvePaging(window.location.search, isDevMode());

  // Held by QuotesListState so the list and search survive opening a quote and coming Back.
  readonly quotes = this.listState.quotes;
  readonly searchTerm = this.listState.searchTerm;
  // A page that already has quotes (coming Back) shows them at once and revalidates quietly; a
  // first visit shows the loading skeleton.
  readonly status = signal<LoadStatus>(this.quotes().length > 0 ? 'success' : 'loading');
  readonly errorMessage = signal('');
  readonly skeletons = [1, 2, 3, 4, 5, 6];

  // Presentation only: the staggered entrance plays once, never again while searching.
  // Already done for users who prefer reduced motion, so cards never wait for an animation event.
  // Also done when returning with a cached list, so Back does not replay the entrance.
  readonly introDone = signal(
    this.quotes().length > 0 ||
      (window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false),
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

  // Every load (initial, refresh, retry) goes through this subject. switchMap cancels the
  // in-flight request, so a slow stale response can never overwrite a newer one.
  private readonly load$ = new Subject<void>();

  constructor() {
    let quietFirstLoad = this.status() === 'success';
    this.load$
      .pipe(
        startWith(undefined),
        tap(() => {
          if (!quietFirstLoad) {
            this.status.set('loading');
          }
          quietFirstLoad = false;
        }),
        switchMap(() =>
          this.quotesService.getQuotes(this.paging.page, this.paging.size).pipe(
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

  reload(): void {
    this.load$.next();
  }
}
