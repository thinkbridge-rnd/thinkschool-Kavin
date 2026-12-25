import { DOCUMENT, isPlatformBrowser } from '@angular/common';
import { Component, DestroyRef, PLATFORM_ID, effect, inject, isDevMode, signal } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { RouterLink } from '@angular/router';
import { resolvePaging } from './dev-paging';
import { QuoteCreate } from './quote-create';
import { QuotesStore } from './quotes-store';

const BASE_TITLE = 'Quotes Explorer';

// The public quotes list (route /quotes). Each card links to the protected detail route.
// All list state lives in QuotesStore; this component only reads it, forwards user actions, and
// owns what is purely presentation: the tab title and the entrance animation.
@Component({
  selector: 'app-quotes-explorer',
  imports: [QuoteCreate, RouterLink],
  templateUrl: './quotes-explorer.html',
  styleUrl: './quotes-explorer.css',
})
export class QuotesExplorer {
  private readonly store = inject(QuotesStore);
  private readonly titleService = inject(Title);
  private readonly destroyRef = inject(DestroyRef);
  private readonly view = inject(DOCUMENT).defaultView; // null while prerendering
  private readonly isBrowser = isPlatformBrowser(inject(PLATFORM_ID));
  private readonly paging = resolvePaging(this.view?.location.search ?? '', isDevMode());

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
      (this.view?.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false),
  );

  constructor() {
    // Every visit asks the API again. A list held from a previous visit stays visible meanwhile.
    // The build-time prerender has no API to ask: it keeps the loading skeleton, which is also
    // what the browser shows first, so hydration matches.
    if (this.isBrowser) {
      this.store.load(this.paging);
    }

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

  // Called after a quote is created.
  reload(): void {
    this.store.refresh();
  }

  retry(): void {
    this.store.retry();
  }
}
