# AGENT-OUTPUT-REVISED.md

Final implementation AFTER the independent review corrections (bug 1: loaded-count hint, bug 2: HTTP error message, plus title cleanup, reduced-motion `introDone`, tighter CSS budget, removal of generated `.vscode` files). The original snapshot is unchanged in `AGENT-OUTPUT.md`. The exact before/after diff is `evidence/review/before-after.diff`.

## quotes-ui/src/main.ts

```ts
import { bootstrapApplication } from '@angular/platform-browser';
import { appConfig } from './app/app.config';
import { QuotesExplorer } from './app/quotes/quotes-explorer';

bootstrapApplication(QuotesExplorer, appConfig).catch((err) => console.error(err));
```n
## quotes-ui/src/app/app.config.ts

```ts
import {
  ApplicationConfig,
  provideBrowserGlobalErrorListeners,
  provideZonelessChangeDetection,
} from '@angular/core';
import { provideHttpClient } from '@angular/common/http';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideZonelessChangeDetection(),
    provideHttpClient(),
  ],
};
```n
## quotes-ui/src/app/quotes/quote.model.ts

```ts
// Mirrors QuotesApi.Models.QuoteResponse. GET /api/quotes returns a bare JSON array of these.
export interface Quote {
  readonly id: number;
  readonly author: string;
  readonly text: string;
}
```n
## quotes-ui/src/app/quotes/quotes.service.ts

```ts
import { HttpClient, HttpParams } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Observable } from 'rxjs';
import { Quote } from './quote.model';

@Injectable({ providedIn: 'root' })
export class QuotesService {
  private readonly http = inject(HttpClient);

  // Relative URL: in development the Angular proxy forwards /api to the Quotes API.
  getQuotes(page: number, size: number): Observable<Quote[]> {
    const params = new HttpParams().set('page', page).set('size', size);
    return this.http.get<Quote[]>('/api/quotes', { params });
  }
}
```n
## quotes-ui/src/app/quotes/quotes-explorer.ts

```ts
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
```n
## quotes-ui/src/app/quotes/quotes-explorer.html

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
              <li class="card" [style.--i]="i < 9 ? i : 9">
                <article>
                  <span class="card-mark" aria-hidden="true">&ldquo;</span>
                  <blockquote>{{ quote.text }}</blockquote>
                  <p class="author">{{ quote.author }}</p>
                </article>
              </li>
            }
          </ul>
        }
      }
    }
  }
</main>
```n
## quotes-ui/src/app/quotes/quotes-explorer.css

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
```n
## quotes-ui/src/app/quotes/quotes-explorer.spec.ts

```ts
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { describe, it, expect, beforeEach, afterEach } from 'vitest';
import { Quote } from './quote.model';
import { QuotesExplorer } from './quotes-explorer';
import { QuotesService } from './quotes.service';

const QUOTES: Quote[] = [
  { id: 1, author: 'Ada Lovelace', text: 'That brain of mine is something more than merely mortal.' },
  { id: 2, author: 'Grace Hopper', text: 'The most dangerous phrase is: we have always done it this way.' },
  { id: 3, author: 'Alan Turing', text: 'We can only see a short distance ahead.' },
];

describe('QuotesService', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  it('getQuotes_PageAndSize_CallsQuotesEndpointWithQueryParams', () => {
    let result: Quote[] | undefined;
    TestBed.inject(QuotesService).getQuotes(1, 20).subscribe((q) => (result = q));

    const req = http.expectOne((r) => r.url === '/api/quotes');
    expect(req.request.method).toBe('GET');
    expect(req.request.params.get('page')).toBe('1');
    expect(req.request.params.get('size')).toBe('20');
    req.flush(QUOTES);

    expect(result).toEqual(QUOTES);
  });
});

describe('QuotesExplorer', () => {
  let fixture: ComponentFixture<QuotesExplorer>;
  let component: QuotesExplorer;
  let http: HttpTestingController;
  let title: Title;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting()],
    });
    http = TestBed.inject(HttpTestingController);
    title = TestBed.inject(Title);
    fixture = TestBed.createComponent(QuotesExplorer);
    component = fixture.componentInstance;
  });

  afterEach(() => http.verify());

  const pendingRequest = (): TestRequest => http.expectOne((r) => r.url === '/api/quotes');
  const el = (): HTMLElement => fixture.nativeElement;
  const cardAuthors = (): string[] =>
    Array.from(el().querySelectorAll('.card .author')).map((n) => n.textContent!.trim());

  // Zoneless: no detectChanges(). whenStable() waits for Angular's own scheduler to render
  // after a signal changed, which is what really happens in the browser.
  async function loadQuotes(quotes: Quote[] = QUOTES): Promise<void> {
    pendingRequest().flush(quotes);
    await fixture.whenStable();
  }

  async function type(value: string): Promise<void> {
    const input = el().querySelector<HTMLInputElement>('#search')!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await fixture.whenStable();
  }

  it('constructor_OnCreate_RequestsFirstPageOfTwentyAndShowsLoading', async () => {
    const req = pendingRequest();
    await fixture.whenStable();

    expect(req.request.params.get('page')).toBe('1');
    expect(req.request.params.get('size')).toBe('20');
    expect(component.status()).toBe('loading');
    expect(el().querySelector('[role="status"]')?.textContent).toContain('Loading quotes');
    req.flush([]);
  });

  it('load_SuccessfulResponse_StoresQuotesAndShowsSuccess', async () => {
    await loadQuotes();

    expect(component.status()).toBe('success');
    expect(component.quotes()).toEqual(QUOTES);
    expect(el().textContent).toContain('Showing 3 of 3 loaded quotes');
  });

  it('load_EmptyApiResponse_ShowsEmptyState', async () => {
    await loadQuotes([]);

    expect(component.status()).toBe('success');
    expect(el().textContent).toContain('No quotes yet');
    expect(el().querySelectorAll('.card').length).toBe(0);
  });

  it('filteredQuotes_SearchByAuthor_ReturnsOnlyThatAuthor', () => {
    component.quotes.set(QUOTES);
    component.searchTerm.set('hopper');

    expect(component.filteredQuotes().map((q) => q.id)).toEqual([2]);
    pendingRequest().flush([]);
  });

  it('filteredQuotes_SearchByText_ReturnsQuotesContainingText', () => {
    component.quotes.set(QUOTES);
    component.searchTerm.set('short distance');

    expect(component.filteredQuotes().map((q) => q.id)).toEqual([3]);
    pendingRequest().flush([]);
  });

  it('filteredQuotes_MixedCaseTerm_MatchesCaseInsensitively', () => {
    component.quotes.set(QUOTES);
    component.searchTerm.set('aDa LoVeLaCe');

    expect(component.filteredQuotes().map((q) => q.id)).toEqual([1]);
    pendingRequest().flush([]);
  });

  it('filteredQuotes_PaddedTerm_IsTrimmed', () => {
    component.quotes.set(QUOTES);
    component.searchTerm.set('   turing  ');

    expect(component.filteredQuotes().map((q) => q.id)).toEqual([3]);
    pendingRequest().flush([]);
  });

  it('filteredQuotes_WhitespaceOnlyTerm_ReturnsAllQuotes', () => {
    component.quotes.set(QUOTES);
    component.searchTerm.set('   ');

    expect(component.filteredQuotes()).toEqual(QUOTES);
    pendingRequest().flush([]);
  });

  it('filteredQuotes_NoMatch_ShowsNoMatchingMessage', async () => {
    await loadQuotes();
    await type('zzz-nothing');

    expect(component.filteredQuotes()).toEqual([]);
    expect(el().textContent).toContain('No matching quotes');
    expect(el().querySelectorAll('.card').length).toBe(0);
  });

  it('filteredQuotes_OnlySearchTermChanges_Recomputes', () => {
    component.quotes.set(QUOTES);
    expect(component.filteredQuotes().length).toBe(3);

    component.searchTerm.set('grace');
    expect(component.filteredQuotes().map((q) => q.id)).toEqual([2]);

    component.searchTerm.set('');
    expect(component.filteredQuotes().length).toBe(3);
    pendingRequest().flush([]);
  });

  it('filteredQuotes_OnlyQuotesChange_Recomputes', () => {
    component.searchTerm.set('alan');
    component.quotes.set(QUOTES);
    expect(component.filteredQuotes().map((q) => q.id)).toEqual([3]);

    component.quotes.set([...QUOTES, { id: 4, author: 'Alan Kay', text: 'The best way to predict the future is to invent it.' }]);
    expect(component.filteredQuotes().map((q) => q.id)).toEqual([3, 4]);
    pendingRequest().flush([]);
  });

  it('load_ApiError_ShowsErrorAndKeepsSearchUsable', async () => {
    pendingRequest().flush('boom', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    expect(component.status()).toBe('error');
    expect(el().querySelector('[role="alert"]')?.textContent).toContain("Couldn't load quotes");
    expect(el().textContent).not.toContain('boom');
  });

  it('retry_AfterFailure_RequestsAgainAndShowsQuotes', async () => {
    pendingRequest().flush('boom', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    el().querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await fixture.whenStable();
    expect(component.status()).toBe('loading');

    await loadQuotes();
    expect(component.status()).toBe('success');
    expect(cardAuthors().length).toBe(3);
  });

  it('refresh_ButtonClicked_ReloadsAndReplacesQuotes', async () => {
    await loadQuotes();

    el().querySelector<HTMLButtonElement>('.nav .icon-btn')!.click();
    await fixture.whenStable();
    expect(component.status()).toBe('loading');

    await loadQuotes([QUOTES[0]]);
    expect(component.quotes()).toEqual([QUOTES[0]]);
    expect(cardAuthors()).toEqual(['Ada Lovelace']);
  });

  it('refresh_StaleResponseArrivesLate_IsIgnored', async () => {
    const first = pendingRequest();
    component.reload();
    const second = pendingRequest();

    expect(first.cancelled).toBe(true);
    second.flush([QUOTES[1]]);
    await fixture.whenStable();

    expect(component.quotes()).toEqual([QUOTES[1]]);
  });

  it('destroy_RequestInFlight_CancelsSubscription', () => {
    const req = pendingRequest();
    fixture.destroy();

    expect(req.cancelled).toBe(true);
  });

  it('render_LoadedQuotes_ShowsAuthorAndTextInCards', async () => {
    await loadQuotes();

    expect(cardAuthors()).toEqual(['Ada Lovelace', 'Grace Hopper', 'Alan Turing']);
    expect(el().querySelector('.card blockquote')?.textContent).toContain('merely mortal');
  });

  it('effect_FilteredCountChanges_UpdatesDocumentTitle', async () => {
    await loadQuotes();
    expect(title.getTitle()).toBe('Quotes Explorer (3)');

    await type('lovelace');
    expect(title.getTitle()).toBe('Quotes Explorer (1)');

    await type('');
    expect(title.getTitle()).toBe('Quotes Explorer (3)');
  });

  // ---- Review regression tests: loaded-count hint (BUG 1) ----
  const hint = (): HTMLElement | null => el().querySelector('.hint');
  const makeQuotes = (n: number): Quote[] =>
    Array.from({ length: n }, (_, i) => ({ id: i + 1, author: `Author ${i + 1}`, text: `Quote text ${i + 1}` }));

  it('hint_WhileLoading_IsHidden', async () => {
    await fixture.whenStable();

    const hintWhileLoading = hint();
    const statusWhileLoading = component.status();
    pendingRequest().flush([]); // flush first so a failing assertion cannot leave an open request
    expect(statusWhileLoading).toBe('loading');
    expect(hintWhileLoading).toBeNull();
  });

  it('hint_AfterApiError_IsHidden', async () => {
    pendingRequest().flush('boom', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    expect(hint()).toBeNull();
  });

  it('hint_ZeroQuotesLoaded_IsHidden', async () => {
    await loadQuotes([]);

    expect(hint()).toBeNull();
  });

  it('hint_OneQuoteLoaded_UsesActualCountAndSingularNoun', async () => {
    await loadQuotes(makeQuotes(1));

    expect(hint()?.textContent?.trim()).toBe('Searches only the 1 quote loaded on this page.');
  });

  it('hint_ThreeQuotesLoaded_UsesActualCountAndPluralNoun', async () => {
    await loadQuotes(makeQuotes(3));

    expect(hint()?.textContent?.trim()).toBe('Searches only the 3 quotes loaded on this page.');
  });

  it('hint_TwentyQuotesLoaded_ShowsTwenty', async () => {
    await loadQuotes(makeQuotes(20));

    expect(hint()?.textContent?.trim()).toBe('Searches only the 20 quotes loaded on this page.');
  });

  it('hint_FilterMatchesFewer_StillShowsLoadedCountNotMatchCount', async () => {
    await loadQuotes(makeQuotes(3));
    await type('Author 2');

    expect(component.filteredQuotes().length).toBe(1);
    expect(hint()?.textContent?.trim()).toBe('Searches only the 3 quotes loaded on this page.');
    expect(el().querySelector('.count')?.textContent).toContain('1 of 3');
  });

  // ---- Review regression tests: error message (BUG 2) ----
  const errorText = (): string => el().querySelector('[role="alert"]')?.textContent ?? '';

  it('error_ServerError500_DoesNotClaimBackendIsNotResponding', async () => {
    pendingRequest().flush('secret stack trace', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    expect(errorText()).not.toContain("isn't responding");
    expect(errorText()).toContain('problem');
    expect(errorText()).not.toContain('secret stack trace');
  });

  it('error_NetworkFailureStatusZero_SaysApiCannotBeReached', async () => {
    pendingRequest().error(new ProgressEvent('error'));
    await fixture.whenStable();

    expect(errorText()).toContain("Can't reach the Quotes API");
  });

  it('error_ClientError404_ShowsGenericMessageWithoutBody', async () => {
    pendingRequest().flush({ detail: 'internal path C:\\secret' }, { status: 404, statusText: 'Not Found' });
    await fixture.whenStable();

    expect(errorText()).not.toContain("isn't responding");
    expect(errorText()).not.toContain('secret');
    expect(errorText()).toContain('404');
  });

  it('error_RetryAfterServerError_ClearsErrorAndShowsQuotes', async () => {
    pendingRequest().flush('x', { status: 500, statusText: 'Server Error' });
    await fixture.whenStable();

    el().querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await fixture.whenStable();
    await loadQuotes(makeQuotes(2));

    expect(component.status()).toBe('success');
    expect(el().querySelector('[role="alert"]')).toBeNull();
    expect(cardAuthors().length).toBe(2);
  });

  // ---- Review additions: title cleanup and reduced motion ----
  it('destroy_AfterTitleEffectRan_RestoresOriginalTitle', async () => {
    pendingRequest().flush([]); // the beforeEach component's request
    fixture.destroy();
    title.setTitle('Original');

    const second = TestBed.createComponent(QuotesExplorer);
    pendingRequest().flush([]);
    await second.whenStable();
    expect(title.getTitle()).toBe('Quotes Explorer (0)');

    second.destroy();

    expect(title.getTitle()).toBe('Original');
  });

  it('introDone_UserPrefersReducedMotion_StartsAsDone', () => {
    pendingRequest().flush([]);
    const original = window.matchMedia;
    window.matchMedia = ((query: string) => ({ matches: true, media: query }) as MediaQueryList) as typeof window.matchMedia;
    try {
      const reduced = TestBed.createComponent(QuotesExplorer);
      http.expectOne((r) => r.url === '/api/quotes').flush([]);
      expect(reduced.componentInstance.introDone()).toBe(true);
    } finally {
      window.matchMedia = original;
    }
  });

  it('introDone_NormalMotion_StartsAsNotDone', () => {
    pendingRequest().flush([]);

    expect(component.introDone()).toBe(false);
  });

  it('filtering_TypingManyTimes_MakesNoAdditionalHttpRequests', async () => {
    await loadQuotes();

    for (const term of ['a', 'ad', 'ada', 'ada ', 'zzz', '']) {
      await type(term);
    }

    http.expectNone((r) => r.url === '/api/quotes');
  });
});
```n
## quotes-ui/src/styles.css

```css
/* Reusable design tokens (emerald 60 / white 30 / tangerine 10). Import these in any app. */
:root {
  --emerald: #006b50;
  --emerald-deep: #003d30;
  --emerald-rich: #008060;
  --white: #ffffff;
  --white-soft: #fafaf8;
  --tangerine: #ff8533; /* decorative accents only: fails AA as text on white */
  --tangerine-soft: #fff0e5;
  --mint: #e8f5ef;
  --text: #102d25;
  --text-muted: #52655f;
  --border: rgb(16 45 37 / 10%);
  --danger: #9a3412;

  --space-1: 0.25rem;
  --space-2: 0.5rem;
  --space-3: 0.75rem;
  --space-4: 1rem;
  --space-5: 1.5rem;
  --space-6: 2rem;
  --space-7: 3rem;
  --space-8: 5rem;

  --radius-sm: 12px;
  --radius-card: 22px;
  --radius-pill: 999px;

  --shadow-card: 0 1px 2px rgb(16 45 37 / 6%), 0 8px 24px rgb(16 45 37 / 6%);
  --shadow-card-hover: 0 2px 4px rgb(16 45 37 / 8%), 0 16px 36px rgb(16 45 37 / 12%);
  --ring: 0 0 0 4px rgb(0 128 96 / 28%);

  --ease: cubic-bezier(0.22, 1, 0.36, 1);
  --dur-press: 120ms;
  --dur-fade: 200ms;
  --dur-hover: 220ms;
  --dur-focus: 250ms;
  --dur-card: 350ms;
  --dur-hero: 450ms;

  --font: -apple-system, BlinkMacSystemFont, 'Inter', 'Segoe UI', sans-serif;
}

*,
*::before,
*::after {
  box-sizing: border-box;
}

html {
  -webkit-text-size-adjust: 100%;
}

body {
  margin: 0;
  overflow-x: hidden;
  background: var(--white-soft);
  color: var(--text);
  font-family: var(--font);
  line-height: 1.5;
  -webkit-font-smoothing: antialiased;
}

.sr-only {
  position: absolute;
  width: 1px;
  height: 1px;
  margin: -1px;
  padding: 0;
  overflow: hidden;
  clip-path: inset(50%);
  white-space: nowrap;
  border: 0;
}

:focus-visible {
  outline: 3px solid var(--emerald-rich);
  outline-offset: 3px;
}
```n
## quotes-ui/proxy.conf.json

```json
{
  "/api": {
    "target": "http://localhost:5171",
    "secure": false
  }
}
```n
## quotes-ui/angular.json

```json
{
  "$schema": "./node_modules/@angular/cli/lib/config/schema.json",
  "version": 1,
  "cli": {
    "packageManager": "npm",
    "analytics": false
  },
  "newProjectRoot": "projects",
  "projects": {
    "quotes-ui": {
      "projectType": "application",
      "schematics": {},
      "root": "",
      "sourceRoot": "src",
      "prefix": "app",
      "architect": {
        "build": {
          "builder": "@angular/build:application",
          "options": {
            "browser": "src/main.ts",
            "tsConfig": "tsconfig.app.json",
            "assets": [
              {
                "glob": "**/*",
                "input": "public"
              }
            ],
            "styles": [
              "src/styles.css"
            ]
          },
          "configurations": {
            "production": {
              "budgets": [
                {
                  "type": "initial",
                  "maximumWarning": "500kB",
                  "maximumError": "1MB"
                },
                {
                  "type": "anyComponentStyle",
                  "maximumWarning": "7kB",
                  "maximumError": "10kB"
                }
              ],
              "outputHashing": "all"
            },
            "development": {
              "optimization": false,
              "extractLicenses": false,
              "sourceMap": true
            }
          },
          "defaultConfiguration": "production"
        },
        "serve": {
          "builder": "@angular/build:dev-server",
          "options": { "proxyConfig": "proxy.conf.json" },
          "configurations": {
            "production": {
              "buildTarget": "quotes-ui:build:production"
            },
            "development": {
              "buildTarget": "quotes-ui:build:development"
            }
          },
          "defaultConfiguration": "development"
        },
        "test": {
          "builder": "@angular/build:unit-test"
        }
      }
    }
  }
}
```n
