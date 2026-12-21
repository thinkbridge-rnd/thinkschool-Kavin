import { Component, computed, effect, inject, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { EMPTY, Subject, catchError, startWith, switchMap, tap } from 'rxjs';
import { Quote } from './quote.model';
import { QuotesService } from './quotes.service';

export type LoadStatus = 'loading' | 'success' | 'error';

export const PAGE = 1;
export const PAGE_SIZE = 20;
const BASE_TITLE = 'Quotes Explorer';

@Component({
  selector: 'app-root',
  templateUrl: './quotes-explorer.html',
  styleUrl: './quotes-explorer.css',
})
export class QuotesExplorer {
  private readonly quotesService = inject(QuotesService);
  private readonly titleService = inject(Title);

  readonly pageSize = PAGE_SIZE;
  readonly quotes = signal<Quote[]>([]);
  readonly searchTerm = signal('');
  readonly status = signal<LoadStatus>('loading');
  readonly skeletons = [1, 2, 3, 4, 5, 6];

  // Presentation only: the staggered entrance plays once, never again while searching.
  readonly introDone = signal(false);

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
            catchError(() => {
              this.status.set('error');
              return EMPTY;
            }),
          ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe();

    // Side effect outside Angular's view: keep the browser tab title in sync.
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

