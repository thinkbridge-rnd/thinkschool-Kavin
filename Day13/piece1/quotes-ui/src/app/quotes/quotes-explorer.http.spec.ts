import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { API_INTERCEPTORS } from '../http/api-interceptors';
import { Quote } from './quote.model';
import { QuotesExplorer } from './quotes-explorer';

// The Quotes Explorer driven through the REAL production interceptor chain (auth, error, retry).
// HTTP is mocked, so this proves how the UI reacts, not how the API answers. The response bodies
// are copied from the real API (Day15/piece1/evidence/contract). Only RxJS's setInterval is
// faked, so Angular's own zoneless scheduler keeps working and no test really waits.
const QUOTES: Quote[] = [
  {
    id: 1,
    author: 'Ada Lovelace',
    text: 'That brain of mine is something more than merely mortal.',
  },
  {
    id: 2,
    author: 'Grace Hopper',
    text: 'The most dangerous phrase is: we have always done it this way.',
  },
];
const REAL_VALIDATION_BODY = {
  type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1',
  title: 'One or more validation errors occurred.',
  status: 400,
  errors: { pagination: ['Invalid page or size. Size must be between 1 and 100.'] },
  traceId: '00-redacted-01',
};

describe('QuotesExplorer through the production interceptors', () => {
  let fixture: ComponentFixture<QuotesExplorer>;
  let http: HttpTestingController;

  beforeEach(() => {
    vi.useFakeTimers({ toFake: ['setInterval', 'clearInterval'] });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(withInterceptors([...API_INTERCEPTORS])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    fixture = TestBed.createComponent(QuotesExplorer);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  const listRequest = (): TestRequest => http.expectOne((r) => r.url === '/api/quotes');
  const el = (): HTMLElement => fixture.nativeElement;
  const alertText = (): string => el().querySelector('[role="alert"]')?.textContent ?? '';
  const settle = (): Promise<void> => fixture.whenStable();
  const fail = (status: number, body: object | null = null): void =>
    listRequest().flush(body, { status, statusText: 'x' });

  it('loading_BeforeTheResponse_ShowsTheLoadingStatus', async () => {
    await settle();

    expect(el().querySelector('[role="status"]')?.textContent).toContain('Loading quotes');
    expect(alertText()).toBe('');
    listRequest().flush([]);
  });

  it('success_Response_ShowsTheQuotes', async () => {
    listRequest().flush(QUOTES);
    await settle();

    expect(el().querySelectorAll('.card .author').length).toBe(2);
    expect(alertText()).toBe('');
  });

  it('empty_EmptyArray_ShowsTheEmptyStateNotAnError', async () => {
    listRequest().flush([]);
    await settle();

    expect(el().textContent).toContain('No quotes yet');
    expect(alertText()).toBe('');
  });

  it('retry_503ThenSuccess_ShowsNoErrorAtAnyPointAndRecovers', async () => {
    fail(503);
    await settle();
    expect(alertText()).toBe(''); // the intermediate failure is invisible
    expect(el().querySelector('[role="status"]')).not.toBeNull(); // still loading

    await vi.advanceTimersByTimeAsync(500);
    listRequest().flush(QUOTES);
    await settle();

    expect(alertText()).toBe('');
    expect(el().querySelectorAll('.card .author').length).toBe(2);
  });

  it('retryExhaustion_Persistent503_ShowsOneFriendlyServerErrorAfterFourAttempts', async () => {
    for (const delay of [0, 500, 1000, 2000]) {
      await vi.advanceTimersByTimeAsync(delay);
      fail(503);
    }
    await settle();

    expect(alertText()).toContain('ran into a problem');
    expect(alertText()).not.toContain('503');
  });

  it('recovery_TryAgainAfterExhaustion_LoadsTheQuotes', async () => {
    for (const delay of [0, 500, 1000, 2000]) {
      await vi.advanceTimersByTimeAsync(delay);
      fail(503);
    }
    await settle();

    el().querySelector<HTMLButtonElement>('[role="alert"] button')!.click();
    await settle();
    listRequest().flush(QUOTES);
    await settle();

    expect(alertText()).toBe('');
    expect(el().querySelectorAll('.card .author').length).toBe(2);
  });

  it('network_Status0Persistent_ShowsCannotReachTheApiAfterRetries', async () => {
    for (const delay of [0, 500, 1000, 2000]) {
      await vi.advanceTimersByTimeAsync(delay);
      listRequest().error(new ProgressEvent('error'));
    }
    await settle();

    expect(alertText()).toContain("Can't reach the Quotes API");
  });

  it('validation_Real400PaginationProblem_ShowsTheFriendlyMessageImmediately', async () => {
    fail(400, REAL_VALIDATION_BODY);
    await settle();

    expect(alertText()).toContain('did not accept this request');
    expect(alertText()).toContain('Size must be between 1 and 100.');
    expect(alertText()).not.toContain('traceId');
    http.expectNone((r) => r.url === '/api/quotes'); // no retry for a 400
  });

  it('badRequest_ShortProblemWithoutErrors_ShowsAGenericMessageAndNoRetry', async () => {
    fail(400, {
      title: 'Invalid request',
      status: 400,
      detail: 'internal detail',
      instance: '/api/quotes',
    });
    await settle();

    expect(alertText()).toContain('could not understand this request');
    expect(alertText()).not.toContain('internal detail');
    http.expectNone((r) => r.url === '/api/quotes');
  });

  it('detail_Missing404_ShowsTheMissingQuoteMessageWithoutRetry', async () => {
    listRequest().flush(QUOTES);
    await settle();
    el().querySelector<HTMLButtonElement>('.card-hit')!.click();
    await settle();
    http.expectOne('/api/quotes/1').flush(null, { status: 404, statusText: 'Not Found' });
    await settle();

    expect(el().textContent).toContain('no longer exists');
    http.expectNone('/api/quotes/1');
  });

  it('detail_SelectingAnotherQuoteDuringRetryBackoff_CancelsTheStaleRequestChain', async () => {
    listRequest().flush(QUOTES);
    await settle();
    const cards = el().querySelectorAll<HTMLButtonElement>('.card-hit');
    cards[0].click();
    await settle();
    http.expectOne('/api/quotes/1').flush(null, { status: 503, statusText: 'x' });
    await vi.advanceTimersByTimeAsync(200); // quote 1 is in its backoff

    cards[1].click(); // switchMap unsubscribes from quote 1, including its pending retry timer
    await settle();
    http.expectOne('/api/quotes/2').flush({ id: 2, author: 'Grace Hopper', text: 'x' });
    await vi.advanceTimersByTimeAsync(60_000);

    http.expectNone('/api/quotes/1'); // the old retry never fired
  });
});
