import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, TestRequest, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { Title } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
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
      providers: [provideZonelessChangeDetection(), provideHttpClient(), provideHttpClientTesting(), provideRouter([])],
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

    el().querySelector<HTMLButtonElement>('button[aria-label="Refresh quotes"]')!.click();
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
