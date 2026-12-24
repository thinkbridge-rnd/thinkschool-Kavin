import { provideHttpClient } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { Component, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { Subject } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { Quote } from './quote.model';
import { QuotesExplorer } from './quotes-explorer';
import { QuotesService } from './quotes.service';
import { QuotesStore } from './quotes-store';

// The real GET /api/quotes answer is a bare JSON array of { id, author, text } (verified against
// QuoteEndpointExtensions.cs and a live isolated API, see Day16/piece2/VERIFICATION.md).
const ADA: Quote = {
  id: 1,
  author: 'Ada Lovelace',
  text: 'That brain of mine is something more than merely mortal.',
};
const GRACE: Quote = {
  id: 2,
  author: 'Grace Hopper',
  text: 'The most dangerous phrase is: we have always done it this way.',
};
const ALAN: Quote = {
  id: 3,
  author: 'Alan Turing',
  text: 'We can only see a short distance ahead.',
};
const QUOTES: readonly Quote[] = [ADA, GRACE, ALAN];
const SERVER_ERROR = { status: 500, statusText: 'Server Error' };

describe('QuotesStore', () => {
  let store: QuotesStore;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    store = TestBed.inject(QuotesStore);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  const listRequest = (): TestRequest => http.expectOne((r) => r.url === '/api/quotes');
  const loadWith = (quotes: readonly Quote[]): void => {
    store.load();
    listRequest().flush(quotes);
  };

  describe('initial state and loading', () => {
    it('initialState_BeforeAnyLoad_IsEmptyAndIdle', () => {
      expect(store.quotes()).toEqual([]);
      expect(store.filteredQuotes()).toEqual([]);
      expect(store.searchTerm()).toBe('');
      expect(store.loadedCount()).toBe(0);
      expect(store.filteredCount()).toBe(0);
      expect(store.loading()).toBe(false);
      expect(store.hasLoaded()).toBe(false);
      expect(store.isEmpty()).toBe(false);
      expect(store.errorMessage()).toBe('');
      expect(store.status()).toBe('loading');
      http.expectNone((r) => r.url === '/api/quotes');
    });

    it('load_RequestInFlight_IsInitialLoading', () => {
      store.load();

      expect(store.isInitialLoading()).toBe(true);
      expect(store.isRefreshing()).toBe(false);
      expect(store.status()).toBe('loading');
      listRequest().flush([]);
    });

    it('load_DefaultPaging_CallsExactRealEndpointWithPageAndSize', () => {
      store.load();

      const req = listRequest();
      expect(req.request.method).toBe('GET');
      expect(req.request.urlWithParams).toBe('/api/quotes?page=1&size=20');
      req.flush([]);
    });

    it('load_BareArrayResponse_StoresQuotesAndSucceeds', () => {
      loadWith(QUOTES);

      expect(store.quotes()).toEqual(QUOTES);
      expect(store.status()).toBe('success');
      expect(store.loading()).toBe(false);
      expect(store.isInitialLoading()).toBe(false);
    });

    it('load_EmptyArray_IsSuccessWithEmptyState', () => {
      loadWith([]);

      expect(store.status()).toBe('success');
      expect(store.isEmpty()).toBe(true);
      expect(store.hasNoMatches()).toBe(false);
      expect(store.loadedCount()).toBe(0);
    });

    it('load_ItemsWrapperInsteadOfBareArray_IsRejectedAsUnexpectedResponse', () => {
      store.load();
      listRequest().flush({ items: [ADA], totalCount: 1 });

      expect(store.status()).toBe('error');
      expect(store.errorMessage()).toContain('unexpected response');
      expect(store.quotes()).toEqual([]);
    });
  });

  describe('failure and retry', () => {
    it('load_ServerError_SetsErrorWithFriendlyMessageAndNoBodyLeak', () => {
      store.load();
      listRequest().flush('secret stack trace', SERVER_ERROR);

      expect(store.status()).toBe('error');
      expect(store.isInitialFailure()).toBe(true);
      expect(store.isRefreshFailure()).toBe(false);
      expect(store.loading()).toBe(false);
      expect(store.errorMessage()).not.toBe('');
      expect(store.errorMessage()).not.toContain('secret');
    });

    it('retry_AfterInitialFailure_ClearsErrorShowsLoadingThenSucceeds', () => {
      store.load();
      listRequest().flush('x', SERVER_ERROR);

      store.retry();
      expect(store.status()).toBe('loading');
      expect(store.errorMessage()).toBe('');
      expect(store.isInitialLoading()).toBe(true);
      listRequest().flush(QUOTES);

      expect(store.status()).toBe('success');
      expect(store.quotes()).toEqual(QUOTES);
    });

    it('refresh_FailsWithExistingData_KeepsQuotesAndReportsRefreshFailure', () => {
      loadWith(QUOTES);

      store.refresh();
      listRequest().flush('x', SERVER_ERROR);

      expect(store.quotes()).toEqual(QUOTES);
      expect(store.status()).toBe('success');
      expect(store.isRefreshFailure()).toBe(true);
      expect(store.isInitialFailure()).toBe(false);
      expect(store.errorMessage()).not.toBe('');
      expect(store.settledQuotes()).toBeNull();
    });

    it('retry_SucceedsAfterFailedRefresh_ClearsTheFailure', () => {
      loadWith(QUOTES);
      store.refresh();
      listRequest().flush('x', SERVER_ERROR);

      store.retry();
      listRequest().flush([ADA]);

      expect(store.isRefreshFailure()).toBe(false);
      expect(store.errorMessage()).toBe('');
      expect(store.quotes()).toEqual([ADA]);
    });
  });

  describe('refreshing', () => {
    it('refresh_WithExistingData_KeepsQuotesAndIsRefreshingNotInitialLoading', () => {
      loadWith(QUOTES);

      store.refresh();

      expect(store.isRefreshing()).toBe(true);
      expect(store.isInitialLoading()).toBe(false);
      expect(store.status()).toBe('success');
      expect(store.quotes()).toEqual(QUOTES);
      expect(store.settledQuotes()).toBeNull();
      listRequest().flush(QUOTES);
      expect(store.settledQuotes()).toEqual(QUOTES);
    });

    it('refresh_EmptyResponseAfterPopulated_ReplacesWithEmptyState', () => {
      loadWith(QUOTES);

      store.refresh();
      listRequest().flush([]);

      expect(store.isEmpty()).toBe(true);
      expect(store.quotes()).toEqual([]);
      expect(store.status()).toBe('success');
    });

    it('refresh_AfterSuccessfulCreate_RevalidatesAndShowsServerList', () => {
      loadWith([ADA]);

      // What the page does on the create form's (created) event.
      store.refresh();
      const req = listRequest();
      expect(req.request.urlWithParams).toBe('/api/quotes?page=1&size=20');
      req.flush([ADA, GRACE]);

      expect(store.quotes()).toEqual([ADA, GRACE]);
    });
  });

  describe('concurrency', () => {
    it('refresh_TwoOverlappingRequests_CancelsFirstAndKeepsLoadingUntilSecond', () => {
      loadWith(QUOTES);

      store.refresh();
      const first = listRequest();
      store.refresh();
      const second = listRequest();

      expect(first.cancelled).toBe(true);
      expect(second.cancelled).toBe(false);
      expect(store.loading()).toBe(true);
      second.flush([GRACE]);
      expect(store.quotes()).toEqual([GRACE]);
      expect(store.loading()).toBe(false);
    });

    it('setSearchTerm_WhileRequestInFlight_KeepsTermAndAppliesItToNewData', () => {
      store.load();

      store.setSearchTerm('hopper');
      listRequest().flush(QUOTES);

      expect(store.searchTerm()).toBe('hopper');
      expect(store.filteredQuotes()).toEqual([GRACE]);
    });

    it('destroy_RequestInFlight_CancelsTheSubscription', () => {
      store.load();
      const req = listRequest();

      TestBed.resetTestingModule();

      expect(req.cancelled).toBe(true);
    });
  });

  describe('paging', () => {
    it('load_DifferentPageAndSize_SendsThoseParamsAndDropsOldQuotes', () => {
      loadWith(QUOTES);

      store.load({ page: 2, size: 5 });

      expect(store.hasLoaded()).toBe(false);
      expect(store.quotes()).toEqual([]);
      expect(store.status()).toBe('loading');
      const req = listRequest();
      expect(req.request.urlWithParams).toBe('/api/quotes?page=2&size=5');
      req.flush([ALAN]);
      expect(store.quotes()).toEqual([ALAN]);
    });

    it('load_SamePagingAgain_KeepsQuotesVisibleWhileRevalidating', () => {
      loadWith(QUOTES);

      store.load({ page: 1, size: 20 });

      expect(store.quotes()).toEqual(QUOTES);
      expect(store.isRefreshing()).toBe(true);
      listRequest().flush(QUOTES);
    });

    it('refresh_AfterPagingChange_UsesTheNewPaging', () => {
      store.load({ page: 3, size: 10 });
      listRequest().flush([ALAN]);

      store.refresh();

      expect(listRequest().request.urlWithParams).toBe('/api/quotes?page=3&size=10');
    });
  });

  describe('search', () => {
    beforeEach(() => loadWith(QUOTES));

    it('setSearchTerm_Author_ReturnsOnlyThatAuthor', () => {
      store.setSearchTerm('hopper');

      expect(store.filteredQuotes()).toEqual([GRACE]);
    });

    it('setSearchTerm_QuoteText_ReturnsQuotesContainingText', () => {
      store.setSearchTerm('short distance');

      expect(store.filteredQuotes()).toEqual([ALAN]);
    });

    it('setSearchTerm_MixedCase_MatchesCaseInsensitively', () => {
      store.setSearchTerm('aDa LoVeLaCe');

      expect(store.filteredQuotes()).toEqual([ADA]);
    });

    it('setSearchTerm_PaddedTerm_IsTrimmed', () => {
      store.setSearchTerm('   turing  ');

      expect(store.filteredQuotes()).toEqual([ALAN]);
    });

    it('setSearchTerm_WhitespaceOnly_ReturnsEveryQuote', () => {
      store.setSearchTerm('   ');

      expect(store.filteredQuotes()).toEqual(QUOTES);
      expect(store.hasNoMatches()).toBe(false);
    });

    it('clearSearch_AfterSearching_RestoresEveryQuote', () => {
      store.setSearchTerm('hopper');

      store.clearSearch();

      expect(store.searchTerm()).toBe('');
      expect(store.filteredQuotes()).toEqual(QUOTES);
    });

    it('setSearchTerm_NoMatch_ReportsNoMatchesNotEmptyApi', () => {
      store.setSearchTerm('zzz-nothing');

      expect(store.filteredQuotes()).toEqual([]);
      expect(store.hasNoMatches()).toBe(true);
      expect(store.isEmpty()).toBe(false);
      expect(store.loadedCount()).toBe(3);
    });

    it('setSearchTerm_ManyChanges_MakesZeroAdditionalHttpRequests', () => {
      for (const term of ['a', 'ad', 'ada', 'ada ', 'zzz', '']) {
        store.setSearchTerm(term);
        store.filteredQuotes();
      }
      store.clearSearch();

      http.expectNone((r) => r.url === '/api/quotes');
    });

    it('counts_WhileFiltering_LoadedStaysAndFilteredFollowsTheTerm', () => {
      store.setSearchTerm('a');
      expect(store.loadedCount()).toBe(3);
      expect(store.filteredCount()).toBe(3);

      store.setSearchTerm('lovelace');
      expect(store.loadedCount()).toBe(3);
      expect(store.filteredCount()).toBe(1);
    });
  });

  describe('immutability', () => {
    it('publicSignals_AtRuntime_ExposeNoSetOrUpdate', () => {
      const exposed = store as unknown as Record<string, { set?: unknown; update?: unknown }>;
      for (const name of [
        'quotes',
        'searchTerm',
        'paging',
        'loading',
        'errorMessage',
        'status',
        'filteredQuotes',
      ]) {
        expect(exposed[name].set, `${name}.set`).toBeUndefined();
        expect(exposed[name].update, `${name}.update`).toBeUndefined();
      }
    });

    it('publicSignals_AtCompileTime_CannotBeWrittenFromOutside', () => {
      // Each line must fail to compile. If a signal ever becomes writable, ts-expect-error
      // turns unused and the build of this spec fails.
      // @ts-expect-error quotes is a read-only computed, not a WritableSignal.
      void store.quotes.set;
      // @ts-expect-error searchTerm is a read-only signal; use setSearchTerm().
      void store.searchTerm.set;
      // @ts-expect-error private state cannot be reached from outside the store.
      void store._quotes;
      expect(true).toBe(true);
    });

    it('refresh_Response_ReplacesTheArrayInsteadOfMutatingIt', () => {
      loadWith([ADA]);
      const before = store.quotes();

      store.refresh();
      listRequest().flush([ADA, GRACE]);

      expect(before).toEqual([ADA]);
      expect(store.quotes()).not.toBe(before);
    });
  });
});

// HttpTestingController refuses to flush a cancelled request, so a late arrival cannot be staged
// with it. These tests use a fake QuotesService whose responses are plain Subjects that keep
// emitting even after the store unsubscribed. That is the worst case switchMap must survive: a
// response that "arrives late" anyway. The store must not let it touch any state.
describe('QuotesStore with responses that arrive out of order', () => {
  let store: QuotesStore;
  let calls: { page: number; size: number; response: Subject<readonly Quote[]> }[];

  beforeEach(() => {
    calls = [];
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        {
          provide: QuotesService,
          useValue: {
            getQuotes: (page: number, size: number) => {
              const response = new Subject<readonly Quote[]>();
              calls.push({ page, size, response });
              return response;
            },
          },
        },
      ],
    });
    store = TestBed.inject(QuotesStore);
  });

  it('refresh_OlderResponseArrivesAfterNewer_CannotOverwriteNewerQuotes', () => {
    store.load();
    store.refresh();
    const [older, newer] = calls;

    newer.response.next([GRACE]);
    older.response.next([ADA]);

    expect(store.quotes()).toEqual([GRACE]);
    expect(store.loading()).toBe(false);
  });

  it('refresh_OlderFailureArrivesAfterNewerSuccess_CannotSetError', () => {
    store.load();
    store.refresh();
    const [older, newer] = calls;

    newer.response.next([GRACE]);
    older.response.error(new Error('late failure'));

    expect(store.errorMessage()).toBe('');
    expect(store.isRefreshFailure()).toBe(false);
    expect(store.quotes()).toEqual([GRACE]);
  });

  it('refresh_OlderResponseWhileNewerPending_DoesNotChangeDataOrLoading', () => {
    store.load();
    calls[0].response.next(QUOTES);
    store.refresh();
    store.refresh();
    const [, older, newer] = calls;

    older.response.next([ADA]);

    expect(store.loading()).toBe(true);
    expect(store.quotes()).toEqual(QUOTES);
    newer.response.next([GRACE]);
    expect(store.quotes()).toEqual([GRACE]);
  });

  it('load_PagingChangedWhileOlderPagingInFlight_OlderResponseNeverShows', () => {
    store.load({ page: 1, size: 20 });
    store.load({ page: 2, size: 20 });
    const [first, second] = calls;

    second.response.next([GRACE]);
    first.response.next([ADA]);

    expect(calls.map((c) => c.page)).toEqual([1, 2]);
    expect(store.quotes()).toEqual([GRACE]);
    expect(store.paging()).toEqual({ page: 2, size: 20 });
  });
});

// HTTP 200 with a body that is an array but not the documented contract. The Week-1 backend can
// never send these (QuoteResponse is { int Id, string Author, string Text }); they simulate a
// contract mismatch. TypeScript generics on HttpClient.get<T>() are erased at runtime, so only a
// runtime check at the response boundary can keep such items out of the store.
describe('QuotesStore with malformed HTTP 200 responses', () => {
  let store: QuotesStore;
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(),
        provideHttpClientTesting(),
      ],
    });
    store = TestBed.inject(QuotesStore);
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  const listRequest = (): TestRequest => http.expectOne((r) => r.url === '/api/quotes');
  const VALID = { id: 1, author: 'Kavin', text: 'Slow progress is better than no progress' };
  const MALFORMED: readonly (readonly [string, unknown])[] = [
    ['missing author (renamed authorName)', { id: 1, authorName: 'Kavin', text: 'Wrong contract' }],
    ['missing text', { id: 1, author: 'Kavin' }],
    ['null author', { id: 1, author: null, text: 'x' }],
    ['numeric text', { id: 1, author: 'Kavin', text: 42 }],
    ['missing id', { author: 'Kavin', text: 'x' }],
    ['string id', { id: '1', author: 'Kavin', text: 'x' }],
    ['zero id', { id: 0, author: 'Kavin', text: 'x' }],
    ['negative id', { id: -5, author: 'Kavin', text: 'x' }],
    ['fractional id', { id: 1.5, author: 'Kavin', text: 'x' }],
    ['id above Int32', { id: 2147483648, author: 'Kavin', text: 'x' }],
    ['NaN-like id (null)', { id: null, author: 'Kavin', text: 'x' }],
    ['null array element', null],
    ['primitive array element', 'quote'],
  ];

  for (const [name, item] of MALFORMED) {
    it(`load_ItemWith_${name.replace(/W+/g, '_')}_IsControlledErrorNotSuccess`, () => {
      store.load();
      listRequest().flush([item]);

      expect(store.status()).toBe('error');
      expect(store.isInitialFailure()).toBe(true);
      expect(store.hasLoaded()).toBe(false);
      expect(store.quotes()).toEqual([]);
      expect(store.errorMessage()).toContain('unexpected response');
      expect(store.errorMessage()).not.toMatch(/404|not found/i);
    });
  }

  it('load_MixedValidAndMalformed_RejectsTheWholeResponse', () => {
    store.load();
    listRequest().flush([VALID, { id: 2, authorName: 'Kavin', text: 'x' }, { ...VALID, id: 3 }]);

    expect(store.status()).toBe('error');
    expect(store.quotes()).toEqual([]);
    expect(store.settledQuotes()).toBeNull();
  });

  it('setSearchTerm_AfterMalformedResponse_DoesNotThrow', () => {
    store.load();
    listRequest().flush([{ id: 1, authorName: 'Kavin', text: 'Wrong contract' }]);

    store.setSearchTerm('kavin');

    expect(() => store.filteredQuotes()).not.toThrow();
    expect(store.filteredQuotes()).toEqual([]);
  });

  it('load_MalformedResponse_IsNotRetriedAutomatically', () => {
    store.load();
    listRequest().flush([{ id: 1 }]);

    http.expectNone((r) => r.url === '/api/quotes');
  });

  it('refresh_MalformedResponse_KeepsThePreviousValidList', () => {
    store.load();
    listRequest().flush([VALID]);

    store.refresh();
    listRequest().flush([{ id: 1, authorName: 'Kavin', text: 'Wrong contract' }]);

    expect(store.quotes()).toEqual([VALID]);
    expect(store.status()).toBe('success');
    expect(store.isRefreshFailure()).toBe(true);
    expect(store.errorMessage()).toContain('unexpected response');
    expect(store.settledQuotes()).toBeNull();
    store.setSearchTerm('kavin');
    expect(store.filteredQuotes()).toEqual([VALID]);
  });

  it('refresh_MalformedAfterEmptyResult_KeepsTheEmptyList', () => {
    store.load();
    listRequest().flush([]);

    store.refresh();
    listRequest().flush([{ id: 1 }]);

    expect(store.isEmpty()).toBe(true);
    expect(store.isRefreshFailure()).toBe(true);
  });

  it('retry_ValidDataAfterMalformedInitialResponse_Recovers', () => {
    store.load();
    listRequest().flush([{ id: 1, authorName: 'Kavin', text: 'x' }]);

    store.retry();
    const statusWhileRetrying = store.status();
    listRequest().flush([VALID]); // flush before asserting so a failure cannot leave a request open

    expect(statusWhileRetrying).toBe('loading');
    expect(store.status()).toBe('success');
    expect(store.errorMessage()).toBe('');
    expect(store.quotes()).toEqual([VALID]);
  });

  it('load_EmptyArray_RemainsASuccessfulEmptyState', () => {
    store.load();
    listRequest().flush([]);

    expect(store.status()).toBe('success');
    expect(store.isEmpty()).toBe(true);
    expect(store.errorMessage()).toBe('');
  });

  it('load_ValidQuoteWithExtraFields_IsAcceptedAndHarmlessFieldsAreNotExposed', () => {
    store.load();
    listRequest().flush([{ ...VALID, id: 2147483647, ownerId: 'x', createdAt: '2026-01-01' }]);

    expect(store.status()).toBe('success');
    expect(store.quotes()).toEqual([{ id: 2147483647, author: 'Kavin', text: VALID.text }]);
  });

  it('load_ValidResponse_ProducesFrozenListAndItemsSoNothingCanMutateThem', () => {
    store.load();
    listRequest().flush([VALID]);

    expect(Object.isFrozen(store.quotes())).toBe(true);
    expect(Object.isFrozen(store.quotes()[0])).toBe(true);
    expect(() => (store.quotes() as Quote[]).push(VALID)).toThrow(TypeError);
    expect(() => ((store.quotes()[0] as { author: string }).author = 'x')).toThrow(TypeError);
  });

  it('refresh_HttpFailureAfterSuccessfulEmptyResult_KeepsEmptyStateWithRefreshFailure', () => {
    store.load();
    listRequest().flush([]);

    store.refresh();
    listRequest().flush('x', SERVER_ERROR);

    expect(store.isEmpty()).toBe(true);
    expect(store.isRefreshFailure()).toBe(true);
    expect(store.status()).toBe('success');
  });

  it('setSearchTerm_WhileRefreshPending_AppliesToTheOldListNowAndTheNewListLater', () => {
    store.load();
    listRequest().flush([VALID, { id: 2, author: 'Grace', text: 'y' }]);
    store.refresh();

    store.setSearchTerm('grace');
    const whilePending = store.filteredQuotes().map((q) => q.id);
    listRequest().flush([{ id: 3, author: 'Grace Hopper', text: 'z' }, VALID]);

    expect(whilePending).toEqual([2]);
    expect(store.filteredQuotes().map((q) => q.id)).toEqual([3]);
  });

  it('load_EmptyStringAuthorAndText_AreStillStrings', () => {
    store.load();
    listRequest().flush([{ id: 1, author: '', text: '' }]);

    expect(store.status()).toBe('success');
  });
});

@Component({ template: '<h1>detail stub</h1>' })
class DetailStub {}

describe('QuotesStore across list -> detail -> back navigation', () => {
  let http: HttpTestingController;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'quotes', component: QuotesExplorer },
          { path: 'quotes/:id', component: DetailStub },
        ]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
  });

  afterEach(() => http.verify());

  const listRequest = (): TestRequest => http.expectOne((r) => r.url === '/api/quotes');

  it('back_AfterDetail_ShowsHeldListAndSearchAtOnceThenRevalidates', async () => {
    const harness = await RouterTestingHarness.create('/quotes');
    listRequest().flush(QUOTES);
    await harness.fixture.whenStable();
    const store = TestBed.inject(QuotesStore);
    store.setSearchTerm('hopper');
    await harness.fixture.whenStable();

    await harness.navigateByUrl('/quotes/2');
    expect(harness.routeNativeElement?.textContent).toContain('detail stub');
    http.expectNone((r) => r.url === '/api/quotes');

    await harness.navigateByUrl('/quotes');
    await harness.fixture.whenStable();
    const el = harness.routeNativeElement as HTMLElement;

    // Shown immediately from the store, with the same search, while the API is asked again.
    expect(el.querySelectorAll('.card').length).toBe(1);
    expect(el.querySelector<HTMLInputElement>('#search')!.value).toBe('hopper');
    expect(el.querySelector('.skeleton')).toBeNull();
    expect(store.isRefreshing()).toBe(true);

    listRequest().flush([GRACE, ALAN]);
    await harness.fixture.whenStable();
    expect(store.quotes()).toEqual([GRACE, ALAN]);
    expect(el.querySelectorAll('.card').length).toBe(1);
  });
});
