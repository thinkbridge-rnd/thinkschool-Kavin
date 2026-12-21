import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { EMPTY, Subject, catchError, startWith, switchMap, tap } from 'rxjs';
import { Quote } from './quote.model';
import { QuotesService } from './quotes.service';

export type LoadStatus = 'loading' | 'success' | 'error';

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

@Component({
  selector: 'app-root',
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
  readonly introDone = signal(window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false);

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

  // Refresh and retry share one path: reload the same page.
  reload(): void {
    this.load$.next();
  }
}
