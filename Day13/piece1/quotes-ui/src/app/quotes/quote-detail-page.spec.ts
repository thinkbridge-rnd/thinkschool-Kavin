import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { API_INTERCEPTORS } from '../http/api-interceptors';
import { Quote } from './quote.model';
import { QuoteDetailPage } from './quote-detail-page';

const LONG_TEXT =
  'Every system you build will be read far more often than it is written. '.repeat(12) +
  'x'.repeat(200);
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
const ALAN: Quote = { id: 3, author: 'Alan Turing', text: LONG_TEXT };

// The page is mounted by a real router on a real route config, so :id arrives exactly as in the
// app. HTTP is mocked: these tests prove what the page SENDS and how it reacts, not the API.
function configure(withProductionInterceptors: boolean): void {
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideHttpClient(
        withProductionInterceptors ? withInterceptors([...API_INTERCEPTORS]) : withInterceptors([]),
      ),
      provideHttpClientTesting(),
      provideRouter([{ path: 'quotes/:id', component: QuoteDetailPage }]),
    ],
  });
}

describe('QuoteDetailPage', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(async () => {
    configure(false);
    http = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create();
  });
  afterEach(() => http.verify());

  const el = (): HTMLElement => harness.routeNativeElement as HTMLElement;
  const detailReq = (id: number | string): TestRequest => http.expectOne(`/api/quotes/${id}`);
  const settle = (): Promise<void> => harness.fixture.whenStable();
  async function open(url: string): Promise<void> {
    await harness.navigateByUrl(url, QuoteDetailPage);
    await settle();
  }
  const text = (selector: string): string =>
    el().querySelector(selector)?.textContent?.trim() ?? '';

  // ---- valid ids ----
  it('route_ValidId_CallsTheExactDetailEndpointWithGet', async () => {
    await open('/quotes/2');

    const req = detailReq(2);
    expect(req.request.method).toBe('GET');
    expect(req.request.url).toBe('/api/quotes/2');
    req.flush(GRACE);
  });

  it('route_MaxInt32Id_IsAccepted', async () => {
    await open('/quotes/2147483647');

    detailReq(2147483647).flush({ ...ADA, id: 2147483647 });
  });

  it('route_BeforeHttpCompletes_ShowsLoadingStatus', async () => {
    await open('/quotes/1');

    expect(text('[role="status"]')).toContain('Loading quote');
    expect(el().querySelector('[role="alert"]')).toBeNull();
    detailReq(1).flush(ADA);
  });

  it('route_SuccessfulResponse_RendersAuthorTextAndId', async () => {
    await open('/quotes/2');
    detailReq(2).flush(GRACE);
    await settle();

    expect(text('.detail-text')).toBe(GRACE.text);
    expect(text('.detail-author')).toBe('Grace Hopper');
    expect(text('.detail-id')).toBe('Quote #2');
    expect(text('h1')).toBe('Quote by Grace Hopper');
    expect(el().querySelector('[role="status"]')).toBeNull();
  });

  it('route_LongQuote_RendersFullTextWithoutTruncation', async () => {
    await open('/quotes/3');
    detailReq(3).flush(ALAN);
    await settle();

    expect(text('.detail-text')).toBe(LONG_TEXT);
  });

  it('route_QuoteWithMarkup_IsRenderedAsTextNotHtml', async () => {
    await open('/quotes/1');
    detailReq(1).flush({ id: 1, author: 'A', text: '<img src=x onerror=alert(1)>' });
    await settle();

    expect(text('.detail-text')).toBe('<img src=x onerror=alert(1)>');
    expect(el().querySelector('.detail-text img')).toBeNull();
  });

  // ---- invalid ids: zero HTTP requests ----
  it.each([
    ['letters', 'abc'],
    ['zero', '0'],
    ['negative', '-1'],
    ['decimal', '1.5'],
    ['leading zero', '007'],
    ['exponent', '1e3'],
    ['one past int32', '2147483648'],
    ['far out of range', '99999999999999999999'],
    ['encoded space', '%201'],
  ])('route_InvalidId_%s_ShowsInvalidStateAndSendsNoRequest', async (_name, id) => {
    await open(`/quotes/${id}`);

    http.expectNone((r) => r.url.startsWith('/api/quotes'));
    expect(text('[role="alert"] h1')).toContain("isn't a valid quote link");
    expect(el().querySelector('[role="status"]')).toBeNull();
    expect(el().querySelector('a[href="/quotes"]')).not.toBeNull();
  });

  it('route_InvalidThenValidId_RecoversAndOnlyTheValidOneIsRequested', async () => {
    await open('/quotes/abc');
    http.expectNone((r) => r.url.startsWith('/api/quotes'));

    await open('/quotes/2');
    detailReq(2).flush(GRACE);
    await settle();

    expect(text('.detail-author')).toBe('Grace Hopper');
  });

  // ---- failures ----
  it('route_Missing404_ShowsNotFoundWithoutRetryButton', async () => {
    await open('/quotes/9');
    detailReq(9).flush(null, { status: 404, statusText: 'Not Found' });
    await settle();

    expect(text('[role="alert"] h1')).toBe('Quote not found');
    expect(text('[role="alert"]')).toContain('no quote #9');
    expect(el().querySelector('button')).toBeNull();
    expect(el().querySelector('a[href="/quotes"].btn')).not.toBeNull();
  });

  it('route_ServerError500_ShowsFriendlyMessageWithoutLeakingTheBody', async () => {
    await open('/quotes/1');
    detailReq(1).flush('secret stack trace', { status: 500, statusText: 'Server Error' });
    await settle();

    expect(text('[role="alert"]')).toContain('ran into a problem');
    expect(el().textContent).not.toContain('secret stack trace');
    expect(el().querySelector('button')).not.toBeNull();
  });

  it('route_NetworkFailure_ShowsCannotReachMessage', async () => {
    await open('/quotes/1');
    detailReq(1).error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
    await settle();

    expect(text('[role="alert"]')).toContain("Can't reach the Quotes API");
  });

  it('retry_AfterFailure_RequestsTheSameIdAgainAndRecovers', async () => {
    await open('/quotes/1');
    detailReq(1).flush(null, { status: 500, statusText: 'x' });
    await settle();

    el().querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();

    expect(text('[role="status"]')).toContain('Loading quote');
    detailReq(1).flush(ADA);
    await settle();
    expect(text('.detail-author')).toBe('Ada Lovelace');
    expect(el().querySelector('[role="alert"]')).toBeNull();
  });

  it('retry_AfterTheIdInTheUrlChanged_RequestsTheCurrentIdNotAStaleOne', async () => {
    await open('/quotes/1');
    detailReq(1).flush(null, { status: 500, statusText: 'x' });
    await settle();
    await open('/quotes/2');
    detailReq(2).flush(null, { status: 500, statusText: 'x' });
    await settle();

    el().querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();

    http.expectNone('/api/quotes/1');
    detailReq(2).flush(GRACE);
  });

  // ---- parameter changes and stale responses ----
  it('paramChange_SameComponentNewId_FetchesAndShowsTheNewQuote', async () => {
    await open('/quotes/1');
    detailReq(1).flush(ADA);
    await settle();
    const firstInstance = harness.routeDebugElement?.componentInstance;

    await open('/quotes/2');
    detailReq(2).flush(GRACE);
    await settle();

    expect(harness.routeDebugElement?.componentInstance).toBe(firstInstance); // reused, not rebuilt
    expect(text('.detail-author')).toBe('Grace Hopper');
    expect(text('.detail-id')).toBe('Quote #2');
  });

  it('paramChange_WhileFirstRequestPending_CancelsTheFirstRequest', async () => {
    await open('/quotes/1');
    const first = detailReq(1);

    await open('/quotes/2');

    expect(first.cancelled).toBe(true);
    detailReq(2).flush(GRACE);
  });

  it('paramChange_ResponseForOldIdArrivesAfterNewId_IsIgnored', async () => {
    await open('/quotes/1');
    const first = detailReq(1);
    await open('/quotes/2');
    const second = detailReq(2);

    second.flush(GRACE);
    await settle();
    // A cancelled request must not be able to deliver data (a late flush throws in the test
    // backend, which is itself the proof that nothing can arrive).
    expect(() => first.flush(ADA)).toThrow();
    await settle();

    expect(text('.detail-author')).toBe('Grace Hopper');
    expect(text('.detail-id')).toBe('Quote #2');
  });

  it('paramChange_StaleErrorAfterNewerSuccess_DoesNotReplaceTheQuote', async () => {
    await open('/quotes/1');
    const first = detailReq(1);
    await open('/quotes/2');
    detailReq(2).flush(GRACE);
    await settle();

    expect(() => first.flush(null, { status: 500, statusText: 'x' })).toThrow();
    await settle();

    expect(text('.detail-author')).toBe('Grace Hopper');
    expect(el().querySelector('[role="alert"]')).toBeNull();
  });

  it('paramChange_ValidToInvalid_ShowsInvalidAndCancelsThePendingRequest', async () => {
    await open('/quotes/1');
    const first = detailReq(1);

    await open('/quotes/abc');

    expect(first.cancelled).toBe(true);
    expect(text('[role="alert"] h1')).toContain("isn't a valid quote link");
    http.expectNone((r) => r.url.startsWith('/api/quotes'));
  });

  it('paramChange_NotFoundThenExistingQuote_ShowsTheQuote', async () => {
    await open('/quotes/9');
    detailReq(9).flush(null, { status: 404, statusText: 'Not Found' });
    await settle();

    await open('/quotes/2');
    detailReq(2).flush(GRACE);
    await settle();

    expect(text('.detail-author')).toBe('Grace Hopper');
    expect(el().querySelector('[role="alert"]')).toBeNull();
  });

  it('destroy_WithPendingRequest_CancelsIt', async () => {
    await open('/quotes/1');
    const pending = detailReq(1);

    harness.fixture.destroy();

    expect(pending.cancelled).toBe(true);
  });

  // ---- response id must match the requested id ----
  // The real API returns the matching id (verified live). These tests use a CONTROLLED, simulated
  // contract violation to prove the page never shows a quote the URL did not ask for.
  const WRONG: Quote = { id: 1, author: 'Kavin', text: 'Wrong quote' };

  it('contract_MatchingResponseId_ShowsTheQuote', async () => {
    await open('/quotes/2');
    detailReq(2).flush(GRACE);
    await settle();

    expect(text('.detail-id')).toBe('Quote #2');
    expect(el().querySelector('[role="alert"]')).toBeNull();
  });

  it('contract_MismatchedResponseId_ShowsFriendlyErrorNotTheQuote', async () => {
    await open('/quotes/2');
    detailReq(2).flush(WRONG);
    await settle();

    expect(el().querySelector('.detail')).toBeNull();
    expect(text('[role="alert"] h1')).toBe("Couldn't load this quote");
    expect(text('[role="alert"]')).toContain('different quote');
    expect(el().querySelector('[role="alert"] button')).not.toBeNull();
  });

  it('contract_MismatchedResponseId_NeverRendersTheWrongQuoteContent', async () => {
    await open('/quotes/2');
    detailReq(2).flush(WRONG);
    await settle();

    expect(el().textContent).not.toContain('Wrong quote');
    expect(el().textContent).not.toContain('Quote #1');
    expect(el().querySelector('[style*="view-transition-name"]')).toBeNull();
  });

  it('contract_MismatchedResponseId_IsNotTreatedAsNotFound', async () => {
    await open('/quotes/2');
    detailReq(2).flush(WRONG);
    await settle();

    expect(el().textContent).not.toContain('Quote not found');
    expect(el().textContent).not.toContain('no quote #2');
  });

  it('contract_MismatchedResponseId_IsNotRetriedAutomatically', async () => {
    await open('/quotes/2');
    detailReq(2).flush(WRONG);
    await settle();

    http.expectNone('/api/quotes/2'); // verify() would also fail on a second request
  });

  it('contract_MismatchedResponseId_ShowsNoRawBackendDetails', async () => {
    await open('/quotes/2');
    detailReq(2).flush({ ...WRONG, internal: 'stack trace /var/app' });
    await settle();

    expect(el().textContent).not.toContain('stack trace');
    expect(text('[role="alert"]')).not.toMatch(/\bid\b.*\b1\b/i);
  });

  it('contract_RetryAfterMismatch_WithCorrectResponse_Succeeds', async () => {
    await open('/quotes/2');
    detailReq(2).flush(WRONG);
    await settle();

    el().querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    detailReq(2).flush(GRACE);
    await settle();

    expect(text('.detail-author')).toBe('Grace Hopper');
    expect(text('.detail-id')).toBe('Quote #2');
    expect(el().querySelector('[role="alert"]')).toBeNull();
  });

  it('contract_MismatchThenRouteChange_NextIdLoadsNormally', async () => {
    await open('/quotes/2');
    detailReq(2).flush(WRONG);
    await settle();

    await open('/quotes/1');
    detailReq(1).flush(ADA);
    await settle();

    expect(text('.detail-author')).toBe('Ada Lovelace');
  });

  // ---- view transition hook ----
  it('success_Card_CarriesTheViewTransitionNameOfTheListCard', async () => {
    await open('/quotes/2');
    detailReq(2).flush(GRACE);
    await settle();

    // The list card for quote 2 uses the same name, which is what lets the browser morph them.
    expect(
      el().querySelector<HTMLElement>('.detail')!.style.getPropertyValue('view-transition-name'),
    ).toBe('quote-2');
  });
});

describe('QuoteDetailPage through the production interceptors', () => {
  let http: HttpTestingController;
  let harness: RouterTestingHarness;

  beforeEach(async () => {
    // Only RxJS's timers are faked, so Angular's own zoneless scheduler keeps working.
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    configure(true);
    http = TestBed.inject(HttpTestingController);
    harness = await RouterTestingHarness.create();
  });
  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  const el = (): HTMLElement => harness.routeNativeElement as HTMLElement;
  const settle = (): Promise<void> => harness.fixture.whenStable();

  it('detail_Missing404_ShowsNotFoundAndIsNotRetried', async () => {
    await harness.navigateByUrl('/quotes/9', QuoteDetailPage);
    http.expectOne('/api/quotes/9').flush(null, { status: 404, statusText: 'Not Found' });
    await vi.advanceTimersByTimeAsync(10_000);
    await settle();

    expect(el().textContent).toContain('Quote not found');
    http.expectNone('/api/quotes/9');
  });

  it('detail_Transient503_IsRetriedThenShowsTheQuote', async () => {
    await harness.navigateByUrl('/quotes/1', QuoteDetailPage);
    http.expectOne('/api/quotes/1').flush(null, { status: 503, statusText: 'x' });
    await settle();
    expect(el().querySelector('[role="alert"]')).toBeNull(); // still retrying, no error shown

    await vi.advanceTimersByTimeAsync(500);
    http.expectOne('/api/quotes/1').flush(ADA);
    await settle();

    expect(el().querySelector('.detail-author')?.textContent).toContain('Ada Lovelace');
  });

  it('detail_NavigatingToAnotherQuoteDuringRetryBackoff_CancelsTheStaleRetryChain', async () => {
    await harness.navigateByUrl('/quotes/1', QuoteDetailPage);
    http.expectOne('/api/quotes/1').flush(null, { status: 503, statusText: 'x' });
    await vi.advanceTimersByTimeAsync(200); // quote 1 is waiting in its backoff

    await harness.navigateByUrl('/quotes/2', QuoteDetailPage); // switchMap unsubscribes, timer included
    http.expectOne('/api/quotes/2').flush(GRACE);
    await vi.advanceTimersByTimeAsync(60_000);
    await settle();

    http.expectNone('/api/quotes/1'); // the old retry never fired
    expect(el().querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });
});
