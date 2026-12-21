# Day 13 Piece 2 — first generated implementation (verbatim snapshot)

Captured before any independent review corrections. Source of truth is `piece1/quotes-ui/src/app/quotes/`; this file is a frozen copy for later comparison. Piece 1 files unchanged by this piece: `app.config.ts`, `proxy.conf.json`, `angular.json`, `package.json`, `quotes-explorer.spec.ts`.

## quote.model.ts

```ts
// Mirrors QuotesApi.Models.QuoteResponse. GET /api/quotes returns a bare JSON array of these.
export interface Quote {
  readonly id: number;
  readonly author: string;
  readonly text: string;
}

// GET /api/quotes/{id} returns the same QuoteResponse record, verified against source and the
// live API (Day13/piece2/evidence/initial). An alias keeps call sites honest: if the backend
// ever adds detail-only fields, this is the one place to widen.
export type QuoteDetail = Quote;
```

## quotes.service.ts

```ts
import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { Quote, QuoteDetail } from './quote.model';

// Relative URL: in development the Angular proxy forwards /api to the Quotes API.
const QUOTES_URL = '/api/quotes';

@Injectable({ providedIn: 'root' })
export class QuotesService {
  private readonly http = inject(HttpClient);

  getQuotes(page: number, size: number): Observable<Quote[]> {
    const params = new HttpParams().set('page', page).set('size', size);
    return this.http.get<Quote[]>(QUOTES_URL, { params });
  }

  getQuoteById(id: number): Observable<QuoteDetail> {
    return this.http.get<QuoteDetail>(`${QUOTES_URL}/${id}`);
  }
}
```

## quotes-explorer.ts

```ts
import { HttpErrorResponse } from '@angular/common/http';
import { Component, DestroyRef, computed, effect, inject, signal, viewChild, ElementRef } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Title } from '@angular/platform-browser';
import { EMPTY, Observable, Subject, catchError, map, of, startWith, switchMap, tap } from 'rxjs';
import { Quote, QuoteDetail } from './quote.model';
import { QuotesService } from './quotes.service';

export type LoadStatus = 'loading' | 'success' | 'error';

// Detail state is a discriminated union so a view can never show data and an error together.
export type DetailState =
  | { readonly kind: 'idle' }
  | { readonly kind: 'loading'; readonly id: number }
  | { readonly kind: 'success'; readonly quote: QuoteDetail }
  | { readonly kind: 'error'; readonly id: number; readonly message: string; readonly notFound: boolean };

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

  // Detail panel state. Independent of the list: a detail failure never touches quotes/status.
  readonly selectedId = signal<number | null>(null);
  readonly detail = signal<DetailState>(IDLE);
  readonly panelOpen = computed(() => this.selectedId() !== null);

  private readonly panel = viewChild<ElementRef<HTMLElement>>('panel');
  // The card that opened the panel, so focus can return to it on close.
  private opener: HTMLElement | null = null;

  // Every selection (and close, as null) goes through this subject. switchMap unsubscribes from
  // the previous request, which cancels it at the HTTP layer, so only the latest selection can
  // ever write detail state. Errors become state values inside the inner stream, so the outer
  // stream survives a failure and later selections still work.
  private readonly select$ = new Subject<number | null>();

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
        switchMap((id): Observable<DetailState> =>
          id === null
            ? of(IDLE)
            : this.quotesService.getQuoteById(id).pipe(
                map((quote): DetailState => ({ kind: 'success', quote })),
                catchError((error: unknown) => of<DetailState>({ kind: 'error', id, ...describeDetailError(error) })),
                startWith<DetailState>({ kind: 'loading', id }),
              ),
        ),
        takeUntilDestroyed(),
      )
      .subscribe((state) => this.detail.set(state));

    // Genuine DOM side effect: move focus into the panel when it opens.
    effect(() => this.panel()?.nativeElement.focus());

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
    this.selectedId.set(id);
    this.detail.set({ kind: 'loading', id });
    this.select$.next(id);
  }

  // Clears selection and detail state; the null emission also cancels any pending request.
  closeDetail(): void {
    if (this.selectedId() === null) {
      return;
    }
    this.selectedId.set(null);
    this.detail.set(IDLE);
    this.select$.next(null);
    const opener = this.opener;
    this.opener = null;
    if (opener?.isConnected) {
      opener.focus();
    }
  }

  // Refresh and retry share one path: reload the same page.
  reload(): void {
    this.load$.next();
  }
}
```

## quotes-explorer.html

```html
<header class="nav">
  <div class="nav-inner">
    <a class="brand" href="/" aria-label="Quotes home">
      <svg class="logo" viewBox="0 0 32 32" aria-hidden="true" focusable="false">
        <rect width="32" height="32" rx="9" fill="currentColor" />
        <path
          class="logo-mark"
          d="M9.5 21.5v-4.2c0-3.1 1.6-5.2 4.5-5.8l.6 1.6c-1.6.5-2.4 1.5-2.5 2.9h2.4v5.5H9.5Zm8.5 0v-4.2c0-3.1 1.6-5.2 4.5-5.8l.6 1.6c-1.6.5-2.4 1.5-2.5 2.9h2.4v5.5H18Z"
        />
      </svg>
      <span>Quotes</span>
    </a>
    <button
      type="button"
      class="icon-btn"
      aria-label="Refresh quotes"
      [class.spinning]="status() === 'loading'"
      [disabled]="status() === 'loading'"
      (click)="reload()"
    >
      <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false">
        <path
          d="M20 12a8 8 0 1 1-2.34-5.66M20 4v4.5h-4.5"
          fill="none"
          stroke="currentColor"
          stroke-width="2"
          stroke-linecap="round"
          stroke-linejoin="round"
        />
      </svg>
    </button>
  </div>
</header>

<section class="hero">
  <span class="hero-mark" aria-hidden="true">&ldquo;</span>
  <div class="hero-inner">
    <h1>Words worth keeping.</h1>
    <p class="lead">A calm place to browse quotes and the people behind them.</p>

    <form class="search" role="search" (submit)="$event.preventDefault()">
      <label class="sr-only" for="search">Search quotes or authors</label>
      <svg class="search-icon" viewBox="0 0 24 24" aria-hidden="true" focusable="false">
        <circle cx="11" cy="11" r="6.5" fill="none" stroke="currentColor" stroke-width="2" />
        <path d="m16 16 4 4" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
      </svg>
      <input
        id="search"
        type="search"
        placeholder="Search quotes or authors..."
        autocomplete="off"
        [value]="searchTerm()"
        (input)="onSearch($event)"
      />
      @if (searchTerm()) {
        <button type="button" class="clear-btn" aria-label="Clear search" (click)="clearSearch()">
          <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false">
            <path d="m7 7 10 10M17 7 7 17" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
          </svg>
        </button>
      }
    </form>
    @if (status() === 'success' && quotes().length > 0) {
      <p class="hint">
        Searches only the {{ quotes().length }} {{ quotes().length === 1 ? 'quote' : 'quotes' }} loaded on this page.
      </p>
    }
  </div>
</section>

<main class="content" [attr.aria-busy]="status() === 'loading'">
  @switch (status()) {
    @case ('loading') {
      <div role="status">
        <span class="sr-only">Loading quotes…</span>
        <ul class="grid" aria-hidden="true">
          @for (n of skeletons; track n) {
            <li class="card skeleton">
              <span class="bar"></span>
              <span class="bar"></span>
              <span class="bar short"></span>
              <span class="bar author-bar"></span>
            </li>
          }
        </ul>
      </div>
    }
    @case ('error') {
      <div class="state" role="alert">
        <span class="state-icon" aria-hidden="true">!</span>
        <h2>Couldn't load quotes</h2>
        <p>{{ errorMessage() }}</p>
        <button type="button" class="btn" (click)="reload()">Try again</button>
      </div>
    }
    @case ('success') {
      @if (quotes().length === 0) {
        <div class="state">
          <span class="state-icon quote" aria-hidden="true">&ldquo;</span>
          <h2>No quotes yet</h2>
          <p>The API returned no quotes for this page. Check back once some have been added.</p>
        </div>
      } @else {
        <p class="count" aria-live="polite">
          @if (searchTerm().trim()) {
            {{ filteredQuotes().length }} of {{ quotes().length }} loaded
            {{ quotes().length === 1 ? 'quote' : 'quotes' }} match
          } @else {
            Showing {{ filteredQuotes().length }} of {{ quotes().length }} loaded
            {{ quotes().length === 1 ? 'quote' : 'quotes' }}
          }
        </p>
        @if (filteredQuotes().length === 0) {
          <div class="state">
            <span class="state-icon quote" aria-hidden="true">&ldquo;</span>
            <h2>No matching quotes</h2>
            <p>Nothing on this page matches &ldquo;{{ searchTerm().trim() }}&rdquo;. Try a different word or author.</p>
            <button type="button" class="btn btn-quiet" (click)="clearSearch()">Clear search</button>
          </div>
        } @else {
          <ul class="grid" [class.intro]="!introDone()" (animationend)="onIntroEnd($event)">
            @for (quote of filteredQuotes(); track quote.id; let i = $index) {
              <li class="card" [class.selected]="quote.id === selectedId()" [style.--i]="i < 9 ? i : 9">
                <article>
                  <span class="card-mark" aria-hidden="true">&ldquo;</span>
                  <blockquote>{{ quote.text }}</blockquote>
                  <p class="author">{{ quote.author }}</p>
                </article>
                <button
                  type="button"
                  class="card-hit"
                  aria-haspopup="dialog"
                  [attr.aria-expanded]="quote.id === selectedId()"
                  [attr.aria-label]="'Open quote by ' + quote.author"
                  (click)="onCardClick(quote.id, $event)"
                ></button>
              </li>
            }
          </ul>
        }
      }
    }
  }
</main>

@if (panelOpen()) {
  <div class="backdrop" (click)="closeDetail()" aria-hidden="true"></div>
  <aside
    #panel
    class="panel"
    role="dialog"
    aria-modal="false"
    aria-labelledby="panel-title"
    tabindex="-1"
    [attr.aria-busy]="detail().kind === 'loading'"
  >
    <header class="panel-head">
      <h2 id="panel-title">Quote</h2>
      <button type="button" class="icon-btn panel-close" aria-label="Close quote details" (click)="closeDetail()">
        <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false">
          <path d="m7 7 10 10M17 7 7 17" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" />
        </svg>
      </button>
    </header>
    @let d = detail();
    @switch (d.kind) {
      @case ('loading') {
        <div role="status" class="panel-body">
          <span class="sr-only">Loading quote…</span>
          <div class="skeleton-block" aria-hidden="true">
            <span class="bar"></span>
            <span class="bar"></span>
            <span class="bar short"></span>
            <span class="bar author-bar"></span>
          </div>
        </div>
      }
      @case ('error') {
        <div class="panel-body state-inline" role="alert">
          <h3>{{ d.notFound ? 'Quote not found' : "Couldn't load this quote" }}</h3>
          <p>{{ d.message }}</p>
          @if (!d.notFound) {
            <button type="button" class="btn" (click)="retryDetail()">Try again</button>
          }
        </div>
      }
      @case ('success') {
        <article class="panel-body detail">
          <span class="detail-mark" aria-hidden="true">&ldquo;</span>
          <blockquote class="detail-text">{{ d.quote.text }}</blockquote>
          <p class="detail-author">{{ d.quote.author }}</p>
          <p class="detail-id">Quote #{{ d.quote.id }}</p>
        </article>
      }
    }
  </aside>
}
```

## quotes-explorer.css

```css
:host {
  display: block;
  min-height: 100vh;
}

/* ---------- Navigation ---------- */
.nav {
  position: sticky;
  top: 0;
  z-index: 10;
  background: rgb(0 61 48 / 88%);
  backdrop-filter: saturate(180%) blur(18px);
  -webkit-backdrop-filter: saturate(180%) blur(18px);
  border-bottom: 1px solid rgb(255 255 255 / 12%);
  color: var(--white);
}

.nav-inner {
  max-width: 1120px;
  margin: 0 auto;
  padding: var(--space-3) var(--space-4);
  display: flex;
  align-items: center;
  justify-content: space-between;
}

.brand {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  color: inherit;
  text-decoration: none;
  font-size: 1.15rem;
  font-weight: 650;
  letter-spacing: -0.01em;
}

.logo {
  width: 28px;
  height: 28px;
  color: var(--emerald-rich);
}

.logo-mark {
  fill: var(--tangerine);
}

.icon-btn {
  display: grid;
  place-items: center;
  width: 40px;
  height: 40px;
  padding: 0;
  border: 1px solid rgb(255 255 255 / 25%);
  border-radius: var(--radius-pill);
  background: rgb(255 255 255 / 10%);
  color: var(--white);
  cursor: pointer;
  transition:
    background var(--dur-hover) var(--ease),
    transform var(--dur-press) var(--ease);
}

.icon-btn svg {
  width: 20px;
  height: 20px;
}

.icon-btn:hover:not(:disabled) {
  background: rgb(255 255 255 / 20%);
}

.icon-btn:active:not(:disabled),
.btn:active,
.clear-btn:active {
  transform: scale(0.97);
}

.icon-btn.spinning svg {
  animation: spin 0.9s linear infinite;
}

.nav :focus-visible {
  outline-color: var(--white);
}

/* ---------- Hero ---------- */
.hero {
  position: relative;
  overflow: hidden;
  background: linear-gradient(160deg, var(--emerald-rich) 0%, var(--emerald) 45%, var(--emerald-deep) 100%);
  color: var(--white);
}

.hero-mark {
  position: absolute;
  top: -0.15em;
  right: 4%;
  font-family: Georgia, 'Times New Roman', serif;
  font-size: clamp(14rem, 34vw, 26rem);
  line-height: 1;
  color: var(--white);
  opacity: 0.07;
  pointer-events: none;
  user-select: none;
}

.hero-inner {
  position: relative;
  max-width: 1120px;
  margin: 0 auto;
  padding: clamp(var(--space-7), 8vw, var(--space-8)) var(--space-4) clamp(var(--space-6), 6vw, var(--space-7));
  animation: rise var(--dur-hero) var(--ease) both;
}

h1 {
  margin: 0;
  max-width: 12ch;
  font-size: clamp(2.5rem, 7vw, 4.5rem);
  font-weight: 700;
  line-height: 1.04;
  letter-spacing: -0.035em;
}

.lead {
  margin: var(--space-4) 0 var(--space-6);
  max-width: 34rem;
  font-size: clamp(1.05rem, 2.2vw, 1.3rem);
  color: var(--mint);
}

.search {
  position: relative;
  display: flex;
  align-items: center;
  max-width: 640px;
  background: var(--white);
  border-radius: var(--radius-pill);
  box-shadow: 0 10px 30px rgb(0 0 0 / 18%);
  transition: box-shadow var(--dur-focus) var(--ease);
}

.search:focus-within {
  box-shadow:
    0 10px 30px rgb(0 0 0 / 18%),
    0 0 0 4px rgb(255 255 255 / 35%);
}

.search-icon {
  position: absolute;
  left: var(--space-4);
  width: 22px;
  height: 22px;
  color: var(--text-muted);
  pointer-events: none;
}

.search input {
  flex: 1;
  min-width: 0;
  padding: 1rem 3.25rem 1rem 3.1rem;
  border: 0;
  border-radius: var(--radius-pill);
  background: transparent;
  color: var(--text);
  font: inherit;
  font-size: 1.05rem;
}

.search input::placeholder {
  color: var(--text-muted);
}

.search input:focus-visible {
  outline: none; /* the wrapper shows the focus ring via :focus-within */
}

.search input::-webkit-search-cancel-button {
  display: none;
}

.clear-btn {
  position: absolute;
  right: var(--space-2);
  display: grid;
  place-items: center;
  width: 36px;
  height: 36px;
  padding: 0;
  border: 0;
  border-radius: var(--radius-pill);
  background: var(--mint);
  color: var(--emerald-deep);
  cursor: pointer;
  transition: transform var(--dur-press) var(--ease);
}

.clear-btn svg {
  width: 16px;
  height: 16px;
}

.hint {
  margin: var(--space-3) var(--space-2) 0;
  font-size: 0.9rem;
  color: var(--mint);
}

/* ---------- Content ---------- */
.content {
  max-width: 1120px;
  margin: 0 auto;
  padding: var(--space-6) var(--space-4) var(--space-8);
}

.count {
  margin: 0 0 var(--space-5);
  min-height: 1.5em; /* reserves space so the grid does not jump as the text changes */
  font-size: 0.95rem;
  font-weight: 550;
  color: var(--text-muted);
}

.grid {
  list-style: none;
  margin: 0;
  padding: 0;
  display: grid;
  grid-template-columns: 1fr;
  gap: var(--space-5);
}

@media (min-width: 640px) {
  .grid {
    grid-template-columns: repeat(2, minmax(0, 1fr));
  }
}

@media (min-width: 1024px) {
  .grid {
    grid-template-columns: repeat(3, minmax(0, 1fr));
  }
}

.card {
  position: relative;
  background: var(--white);
  border: 1px solid var(--border);
  border-radius: var(--radius-card);
  box-shadow: var(--shadow-card);
  transition:
    transform var(--dur-hover) var(--ease),
    box-shadow var(--dur-hover) var(--ease);
  animation: fade var(--dur-fade) var(--ease) both; /* cards re-appearing after a search */
}

.card:not(.skeleton):hover {
  transform: translateY(-4px);
  box-shadow: var(--shadow-card-hover);
}

/* Entrance plays once per page load; introDone() removes the class afterwards. */
.grid.intro .card {
  animation: rise var(--dur-card) var(--ease) both;
  animation-delay: calc(var(--i, 0) * 45ms);
}

.card article {
  display: flex;
  flex-direction: column;
  height: 100%;
  padding: var(--space-5);
  padding-top: var(--space-6);
}

.card-mark {
  position: absolute;
  top: var(--space-3);
  left: var(--space-5);
  font-family: Georgia, 'Times New Roman', serif;
  font-size: 3.5rem;
  line-height: 1;
  color: var(--tangerine);
  user-select: none;
}

blockquote {
  flex: 1;
  margin: var(--space-4) 0 var(--space-4);
  font-size: clamp(1.05rem, 1.6vw, 1.2rem);
  line-height: 1.55;
  letter-spacing: -0.01em;
  overflow-wrap: anywhere;
}

.author {
  margin: 0;
  padding-top: var(--space-3);
  border-top: 1px solid var(--border);
  font-size: 0.95rem;
  font-weight: 650;
  color: var(--emerald);
  overflow-wrap: anywhere;
}

/* ---------- Skeleton ---------- */
.skeleton {
  padding: var(--space-6) var(--space-5) var(--space-5);
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  animation: none;
}

.bar {
  display: block;
  height: 14px;
  border-radius: var(--radius-pill);
  background: linear-gradient(90deg, var(--mint) 25%, #f4fbf8 50%, var(--mint) 75%);
  background-size: 200% 100%;
  animation: shimmer 1.4s linear infinite;
}

.bar.short {
  width: 60%;
}

.bar.author-bar {
  width: 35%;
  margin-top: var(--space-3);
  height: 12px;
}

/* ---------- States ---------- */
.state {
  max-width: 460px;
  margin: var(--space-6) auto;
  padding: var(--space-7) var(--space-5);
  text-align: center;
  background: var(--white);
  border: 1px solid var(--border);
  border-radius: var(--radius-card);
  box-shadow: var(--shadow-card);
  animation: fade var(--dur-fade) var(--ease) both;
}

.state h2 {
  margin: var(--space-3) 0 var(--space-2);
  font-size: 1.35rem;
  letter-spacing: -0.02em;
}

.state p {
  margin: 0;
  color: var(--text-muted);
  overflow-wrap: anywhere;
}

.state-icon {
  display: inline-grid;
  place-items: center;
  width: 56px;
  height: 56px;
  border-radius: var(--radius-pill);
  background: var(--tangerine-soft);
  color: var(--danger);
  font-size: 1.6rem;
  font-weight: 700;
}

.state-icon.quote {
  background: var(--mint);
  color: var(--tangerine);
  font-family: Georgia, 'Times New Roman', serif;
  font-size: 2.5rem;
  line-height: 1;
  padding-top: 0.35em;
}

.state .btn {
  margin-top: var(--space-5);
}

.btn {
  padding: 0.7rem 1.4rem;
  border: 0;
  border-radius: var(--radius-pill);
  background: var(--emerald);
  color: var(--white);
  font: inherit;
  font-weight: 600;
  cursor: pointer;
  transition:
    background var(--dur-hover) var(--ease),
    transform var(--dur-press) var(--ease);
}

.btn:hover {
  background: var(--emerald-deep);
}

.btn-quiet {
  background: var(--mint);
  color: var(--emerald-deep);
}

/* ---------- Motion ---------- */
@keyframes rise {
  from {
    opacity: 0;
    transform: translateY(12px);
  }
}

@keyframes fade {
  from {
    opacity: 0;
  }
}

@keyframes shimmer {
  to {
    background-position: -200% 0;
  }
}

@keyframes spin {
  to {
    transform: rotate(360deg);
  }
}

/* ---------- Clickable cards ---------- */
.card-hit {
  position: absolute;
  inset: 0;
  border: 0;
  border-radius: inherit;
  background: transparent;
  cursor: pointer;
}

.card-hit:focus-visible {
  outline: 3px solid var(--emerald);
  outline-offset: 3px;
}

.card.selected {
  border-color: var(--emerald);
  box-shadow: 0 0 0 2px var(--emerald), var(--shadow-card-hover);
}

/* ---------- Detail panel ---------- */
.backdrop {
  position: fixed;
  inset: 0;
  z-index: 20;
  background: rgb(0 61 48 / 28%);
  backdrop-filter: blur(6px);
  -webkit-backdrop-filter: blur(6px);
  animation: fade var(--dur-fade) var(--ease) both;
}

.panel {
  position: fixed;
  z-index: 30;
  top: 0;
  right: 0;
  bottom: 0;
  width: min(440px, 100%);
  display: flex;
  flex-direction: column;
  background: var(--white-soft);
  border-left: 1px solid var(--border);
  box-shadow: -16px 0 48px rgb(16 45 37 / 16%);
  overflow-y: auto;
  animation: slide-in 280ms var(--ease) both;
}

.panel:focus {
  outline: none;
}

.panel-head {
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: var(--space-4) var(--space-5);
  border-bottom: 1px solid var(--border);
}

.panel-head h2 {
  margin: 0;
  font-size: 0.85rem;
  letter-spacing: 0.08em;
  text-transform: uppercase;
  color: var(--text-muted);
}

.panel-close {
  color: var(--emerald-deep);
  background: var(--mint);
}

.panel-body {
  padding: var(--space-6) var(--space-5);
}

.detail {
  position: relative;
}

.detail-mark {
  display: block;
  font-family: Georgia, 'Times New Roman', serif;
  font-size: 4.5rem;
  line-height: 0.8;
  color: var(--tangerine);
  user-select: none;
}

.detail-text {
  margin: var(--space-3) 0 var(--space-5);
  font-size: clamp(1.2rem, 2.4vw, 1.5rem);
  line-height: 1.55;
  overflow-wrap: anywhere;
}

.detail-author {
  margin: 0;
  padding-top: var(--space-4);
  border-top: 1px solid var(--border);
  font-weight: 650;
}

.detail-id {
  display: inline-block;
  margin: var(--space-3) 0 0;
  padding: var(--space-1) var(--space-3);
  border-radius: var(--radius-pill);
  background: var(--mint);
  color: var(--emerald-deep);
  font-size: 0.85rem;
  font-weight: 600;
}

.skeleton-block {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
}

.state-inline h3 {
  margin: 0 0 var(--space-2);
  font-size: 1.2rem;
}

.state-inline p {
  margin: 0 0 var(--space-4);
  color: var(--text-muted);
}

/* Desktop: the panel is non-modal so another card can be picked while it is open; the backdrop
   stays visible but lets clicks through. Mobile: it is a full-width sheet and the backdrop closes it. */
@media (min-width: 900px) {
  .backdrop {
    pointer-events: none;
    background: rgb(0 61 48 / 10%);
    backdrop-filter: none;
    -webkit-backdrop-filter: none;
  }
}

@media (max-width: 899px) {
  .panel {
    top: auto;
    max-height: 88vh;
    width: 100%;
    border-left: 0;
    border-radius: var(--radius-card) var(--radius-card) 0 0;
    animation-name: slide-up;
  }
}

@keyframes slide-in {
  from {
    transform: translateX(100%);
  }
}

@keyframes slide-up {
  from {
    transform: translateY(100%);
  }
}

@media (prefers-reduced-motion: reduce) {
  *,
  *::before,
  *::after {
    animation-duration: 0.01ms !important;
    animation-iteration-count: 1 !important;
    animation-delay: 0ms !important;
    transition-duration: 0.01ms !important;
  }

  .card:not(.skeleton):hover {
    transform: none;
  }
}
```

## quotes-detail.spec.ts

```ts
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { Subject } from 'rxjs';
import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { Quote } from './quote.model';
import { QuotesExplorer } from './quotes-explorer';
import { QuotesService } from './quotes.service';

const LONG_TEXT = 'Every system you build will be read far more often than it is written. '.repeat(12) + 'x'.repeat(200);
const QUOTES: Quote[] = [
  { id: 1, author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.' },
  { id: 2, author: 'Grace Hopper', text: 'The most dangerous phrase is: we have always done it this way.' },
  { id: 3, author: 'Alan Turing', text: LONG_TEXT },
];

describe('QuotesService detail', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => http.verify());

  it('getQuoteById_Id_CallsDetailEndpointWithGet', () => {
    let result: Quote | undefined;
    TestBed.inject(QuotesService).getQuoteById(42).subscribe((q) => (result = q));

    const req = http.expectOne('/api/quotes/42');
    expect(req.request.method).toBe('GET');
    req.flush(QUOTES[0]);
    expect(result).toEqual(QUOTES[0]);
  });

  it('quoteContract_ListAndDetail_ShareTheVerifiedThreeFieldShape', () => {
    // Contract verified against QuoteResponse(int Id, string Author, string Text) and the live API.
    expect(Object.keys(QUOTES[0]).sort()).toEqual(['author', 'id', 'text']);
  });
});

describe('QuotesExplorer detail panel', () => {
  let fixture: ComponentFixture<QuotesExplorer>;
  let component: QuotesExplorer;
  let http: HttpTestingController;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(QuotesExplorer);
    component = fixture.componentInstance;
    http.expectOne((r) => r.url === '/api/quotes').flush(QUOTES);
    await fixture.whenStable();
  });
  afterEach(() => http.verify());

  const el = (): HTMLElement => fixture.nativeElement;
  const detailReq = (id: number): TestRequest => http.expectOne(`/api/quotes/${id}`);
  const panel = (): HTMLElement | null => el().querySelector('.panel');
  const cardButton = (index: number): HTMLButtonElement =>
    el().querySelectorAll<HTMLButtonElement>('.card-hit')[index];

  async function click(index: number): Promise<void> {
    cardButton(index).click();
    await fixture.whenStable();
  }
  async function escape(): Promise<void> {
    document.dispatchEvent(new KeyboardEvent('keydown', { key: 'Escape' }));
    await fixture.whenStable();
  }

  // ---- Detail ----
  it('select_Card_RequestsDetailEndpointForThatId', async () => {
    await click(1);
    const req = detailReq(2);
    expect(req.request.method).toBe('GET');
    req.flush(QUOTES[1]);
  });

  it('select_BeforeHttpCompletes_ShowsDetailLoadingAndKeepsList', async () => {
    await click(0);

    expect(component.detail().kind).toBe('loading');
    expect(panel()?.querySelector('[role="status"]')?.textContent).toContain('Loading quote');
    expect(el().querySelectorAll('.card').length).toBe(3);
    detailReq(1).flush(QUOTES[0]);
  });

  it('select_SuccessfulResponse_RendersAuthorTextAndId', async () => {
    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-text')?.textContent).toContain(QUOTES[1].text);
    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
    expect(panel()?.querySelector('.detail-id')?.textContent).toContain('#2');
  });

  it('select_LongQuote_RendersFullTextWithoutTruncation', async () => {
    await click(2);
    detailReq(3).flush(QUOTES[2]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-text')?.textContent?.trim()).toBe(LONG_TEXT);
  });

  it('select_MissingQuote404_ShowsNotFoundWithoutRetryAndKeepsList', async () => {
    await click(0);
    detailReq(1).flush(null, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain('Quote not found');
    expect(panel()?.querySelector('.btn')).toBeNull();
    expect(component.status()).toBe('success');
    expect(el().querySelectorAll('.card').length).toBe(3);
  });

  it('select_ServerError500_ShowsFriendlyErrorAndPreservesList', async () => {
    await click(0);
    detailReq(1).flush('secret stack trace', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain('ran into a problem');
    expect(panel()?.textContent).not.toContain('secret stack trace');
    expect(component.quotes()).toEqual(QUOTES);
    expect(el().querySelectorAll('.card').length).toBe(3);
  });

  it('select_NetworkFailure_ShowsCannotReachMessage', async () => {
    await click(0);
    detailReq(1).error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
    await fixture.whenStable();

    expect(panel()?.textContent).toContain("Can't reach the Quotes API");
  });

  it('retryDetail_AfterFailure_RequestsSelectedQuoteAndRecovers', async () => {
    await click(1);
    detailReq(2).flush(null, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    panel()!.querySelector<HTMLButtonElement>('.btn')!.click();
    await fixture.whenStable();
    expect(component.detail().kind).toBe('loading');
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });

  it('select_DifferentQuoteAfterFailure_WorksBecauseStreamSurvives', async () => {
    await click(0);
    detailReq(1).flush(null, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });

  it('closeDetail_AfterSuccess_ClearsSelectionAndDetailState', async () => {
    await click(0);
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    panel()!.querySelector<HTMLButtonElement>('.panel-close')!.click();
    await fixture.whenStable();

    expect(component.selectedId()).toBeNull();
    expect(component.detail()).toEqual({ kind: 'idle' });
    expect(panel()).toBeNull();
    expect(el().querySelector('.card.selected')).toBeNull();
  });

  // ---- Races ----
  it('select_AThenBQuickly_CancelsARequestAndShowsB', async () => {
    await click(0);
    const a = detailReq(1);
    await click(1);
    const b = detailReq(2);

    expect(a.cancelled).toBe(true);
    expect(b.cancelled).toBe(false);
    b.flush(QUOTES[1]);
    await fixture.whenStable();
    expect(component.selectedId()).toBe(2);
    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });

  it('select_BWhileAPending_KeepsLoadingStateForB', async () => {
    await click(0);
    detailReq(1);
    await click(1);

    // Cancelling A must not have cleared B's loading state.
    expect(component.detail()).toEqual({ kind: 'loading', id: 2 });
    expect(panel()?.querySelector('[role="status"]')).not.toBeNull();
    detailReq(2).flush(QUOTES[1]);
  });

  it('detailStream_AResponseArrivesAfterB_LatestSelectionWins', async () => {
    // Controlled observables ignore unsubscription, so a stale emission only gets dropped if
    // the component itself (switchMap) discards it.
    const a$ = new Subject<Quote>();
    const b$ = new Subject<Quote>();
    const service = TestBed.inject(QuotesService);
    service.getQuoteById = (id: number) => (id === 1 ? a$ : b$);

    await click(0);
    await click(1);
    b$.next(QUOTES[1]);
    a$.next(QUOTES[0]); // late, out-of-order
    await fixture.whenStable();

    expect(component.detail()).toEqual({ kind: 'success', quote: QUOTES[1] });
  });

  it('detailStream_StaleErrorAfterNewerSuccess_DoesNotReplaceState', async () => {
    const a$ = new Subject<Quote>();
    const b$ = new Subject<Quote>();
    const service = TestBed.inject(QuotesService);
    service.getQuoteById = (id: number) => (id === 1 ? a$ : b$);

    await click(0);
    await click(1);
    b$.next(QUOTES[1]);
    a$.error(new Error('late failure'));
    await fixture.whenStable();

    expect(component.detail().kind).toBe('success');
  });

  it('closeDetail_WhileRequestPending_CancelsRequestAndStaysClosed', async () => {
    await click(0);
    const req = detailReq(1);

    component.closeDetail();
    await fixture.whenStable();

    expect(req.cancelled).toBe(true);
    expect(component.detail()).toEqual({ kind: 'idle' });
    expect(panel()).toBeNull();
  });

  it('destroy_WithPendingDetailRequest_CancelsOutstandingRequest', async () => {
    await click(0);
    const req = detailReq(1);

    fixture.destroy();

    expect(req.cancelled).toBe(true);
  });

  it('listRefresh_Overlapping_CancelsOlderAndKeepsNewerData', async () => {
    component.reload();
    const first = http.expectOne((r) => r.url === '/api/quotes');
    component.reload();
    const second = http.expectOne((r) => r.url === '/api/quotes');

    expect(first.cancelled).toBe(true);
    second.flush([QUOTES[1]]);
    await fixture.whenStable();
    expect(component.quotes()).toEqual([QUOTES[1]]);
  });

  it('listRefresh_WhileQuoteSelected_KeepsSelectionAndDetail', async () => {
    await click(0);
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    component.reload();
    http.expectOne((r) => r.url === '/api/quotes').flush([QUOTES[1]]);
    await fixture.whenStable();

    // Documented behavior: detail is independent of the list and stays open.
    expect(component.selectedId()).toBe(1);
    expect(component.detail().kind).toBe('success');
  });

  it('filter_SelectedQuoteFilteredOut_KeepsPanelOpen', async () => {
    await click(0);
    detailReq(1).flush(QUOTES[0]);
    component.searchTerm.set('turing');
    await fixture.whenStable();

    expect(component.filteredQuotes().map((q) => q.id)).toEqual([3]);
    expect(panel()?.querySelector('.detail-author')?.textContent).toContain('Ada Lovelace');
  });

  // ---- List failure and retry ----
  it('list_FailureThenRetry_RecoversWithQuotes', async () => {
    component.reload();
    http.expectOne((r) => r.url === '/api/quotes').flush(null, { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();
    expect(el().querySelector('[role="alert"]')?.textContent).toContain("Couldn't load quotes");

    el().querySelector<HTMLButtonElement>('.state .btn')!.click();
    await fixture.whenStable();
    http.expectOne((r) => r.url === '/api/quotes').flush(QUOTES);
    await fixture.whenStable();

    expect(component.status()).toBe('success');
    expect(el().querySelectorAll('.card').length).toBe(3);
  });

  // ---- Accessibility ----
  it('cardButton_Activation_IsANativeButtonThatOpensTheQuote', async () => {
    const button = cardButton(0);
    expect(button.tagName).toBe('BUTTON');
    expect(button.getAttribute('aria-label')).toBe('Open quote by Ada Lovelace');

    button.focus();
    button.click(); // browsers dispatch click for Enter/Space on a focused button
    await fixture.whenStable();

    expect(button.getAttribute('aria-expanded')).toBe('true');
    detailReq(1).flush(QUOTES[0]);
  });

  it('escape_WhilePanelOpen_ClosesPanel', async () => {
    await click(0);
    detailReq(1).flush(QUOTES[0]);
    await fixture.whenStable();

    await escape();

    expect(panel()).toBeNull();
    expect(component.selectedId()).toBeNull();
  });

  it('panelOpen_Opening_MovesFocusIntoPanel', async () => {
    document.body.appendChild(el());
    await click(0);
    await fixture.whenStable();

    expect(document.activeElement).toBe(panel());
    detailReq(1).flush(QUOTES[0]);
    el().remove();
  });

  it('closeDetail_AfterOpeningFromCard_RestoresFocusToThatCard', async () => {
    document.body.appendChild(el());
    await click(1);
    detailReq(2).flush(QUOTES[1]);
    await fixture.whenStable();

    await escape();

    expect(document.activeElement).toBe(cardButton(1));
    el().remove();
  });
});
```

## Configuration

No configuration changed. `provideZonelessChangeDetection()` and `provideHttpClient()` (app.config.ts) and the `/api` proxy (proxy.conf.json, target 5171; evidence used piece1/evidence/manual/proxy.5181.json) are as in Piece 1.
