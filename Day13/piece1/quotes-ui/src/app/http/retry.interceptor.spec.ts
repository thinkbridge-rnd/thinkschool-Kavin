import {
  HttpClient,
  HttpErrorResponse,
  provideHttpClient,
  withInterceptors,
} from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { RETRY_DELAYS_MS, retryInterceptor } from './retry.interceptor';

// The retry interceptor alone, so these tests prove its own rules. Time is fake: nothing waits.
describe('retryInterceptor', () => {
  let http: HttpTestingController;
  let client: HttpClient;
  const URL = '/api/quotes';

  beforeEach(() => {
    vi.useFakeTimers();
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(withInterceptors([retryInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    client = TestBed.inject(HttpClient);
  });

  afterEach(() => {
    http.verify();
    vi.useRealTimers();
  });

  const fail = (status: number): void =>
    http.expectOne(URL).flush(null, { status, statusText: 'x' });
  const failNetwork = (): void => http.expectOne(URL).error(new ProgressEvent('error'));

  function getInto(): { values: unknown[]; errors: HttpErrorResponse[]; stop: () => void } {
    const values: unknown[] = [];
    const errors: HttpErrorResponse[] = [];
    const sub = client.get(URL).subscribe({
      next: (v) => values.push(v),
      error: (e: HttpErrorResponse) => errors.push(e),
    });
    return { values, errors, stop: () => sub.unsubscribe() };
  }

  it('delays_AreTheAgreedBoundedExponentialSequence', () => {
    expect(RETRY_DELAYS_MS).toEqual([500, 1000, 2000]);
  });

  it('get_Success_SendsOneRequestAndNeverRetries', () => {
    const result = getInto();
    http.expectOne(URL).flush([{ id: 1 }]);
    vi.advanceTimersByTime(10_000);

    expect(result.values).toEqual([[{ id: 1 }]]);
    http.expectNone(URL);
  });

  it.each([502, 503])('get_%i_ThenSuccess_RetriesOnceAndDeliversTheResponse', (status) => {
    const result = getInto();
    fail(status);
    http.expectNone(URL); // waiting for the backoff, nothing sent yet
    vi.advanceTimersByTime(500);
    http.expectOne(URL).flush([{ id: 1 }]);

    expect(result.values).toEqual([[{ id: 1 }]]);
    expect(result.errors).toEqual([]);
  });

  it('get_504GatewayTimeout_IsNotRetried', () => {
    const result = getInto();
    fail(504);
    vi.advanceTimersByTime(10_000);

    http.expectNone(URL);
    expect(result.errors[0].status).toBe(504);
  });

  it('get_NetworkFailureStatus0_ThenSuccess_RetriesAndDeliversTheResponse', () => {
    const result = getInto();
    failNetwork();
    vi.advanceTimersByTime(500);
    http.expectOne(URL).flush([]);

    expect(result.values).toEqual([[]]);
    expect(result.errors).toEqual([]);
  });

  it('get_AlwaysFailing503_UsesExactlyFourAttemptsWithDelays500_1000_2000ThenFails', () => {
    const result = getInto();

    fail(503); // attempt 1
    vi.advanceTimersByTime(499);
    http.expectNone(URL);
    vi.advanceTimersByTime(1); // 500 ms after attempt 1
    fail(503); // attempt 2

    vi.advanceTimersByTime(999);
    http.expectNone(URL);
    vi.advanceTimersByTime(1); // 1000 ms after attempt 2
    fail(503); // attempt 3

    vi.advanceTimersByTime(1999);
    http.expectNone(URL);
    expect(result.errors).toEqual([]); // still waiting: no error has reached the consumer
    vi.advanceTimersByTime(1); // 2000 ms after attempt 3
    fail(503); // attempt 4: the last one

    expect(result.errors.length).toBe(1);
    expect(result.errors[0].status).toBe(503);
    vi.advanceTimersByTime(60_000);
    http.expectNone(URL); // no fifth attempt, ever
  });

  it('get_FailureThenDifferentTransientFailureThenSuccess_KeepsCounting', () => {
    const result = getInto();
    fail(502);
    vi.advanceTimersByTime(500);
    failNetwork();
    vi.advanceTimersByTime(1000);
    http.expectOne(URL).flush([]);

    expect(result.values.length).toBe(1);
    expect(result.errors).toEqual([]);
  });

  it.each([400, 401, 403, 404, 409, 500, 501])(
    'get_%i_IsNotTransient_FailsImmediatelyWithOneRequest',
    (status) => {
      const result = getInto();
      fail(status);
      vi.advanceTimersByTime(60_000);

      expect(result.errors.length).toBe(1);
      expect(result.errors[0].status).toBe(status);
      http.expectNone(URL);
    },
  );

  it.each(['POST', 'PUT', 'PATCH', 'DELETE'])('%s_Transient503_IsNeverRetried', (method) => {
    const errors: HttpErrorResponse[] = [];
    client
      .request(method, URL, { body: {} })
      .subscribe({ error: (e: HttpErrorResponse) => errors.push(e) });
    fail(503);
    vi.advanceTimersByTime(60_000);

    expect(errors.length).toBe(1);
    http.expectNone(URL);
  });

  it('post_NetworkFailure_IsNeverRetried', () => {
    const errors: HttpErrorResponse[] = [];
    client.post(URL, {}).subscribe({ error: (e: HttpErrorResponse) => errors.push(e) });
    failNetwork();
    vi.advanceTimersByTime(60_000);

    expect(errors.length).toBe(1);
    http.expectNone(URL);
  });

  it('unsubscribe_DuringBackoff_CancelsTheRetryAndSendsNothingMore', () => {
    const result = getInto();
    fail(503);
    vi.advanceTimersByTime(250); // half way through the first backoff
    result.stop();
    vi.advanceTimersByTime(60_000);

    http.expectNone(URL);
    expect(result.values).toEqual([]);
    expect(result.errors).toEqual([]);
  });

  it('unsubscribe_WhileAttemptIsInFlight_CancelsTheHttpRequest', () => {
    const result = getInto();
    const req = http.expectOne(URL);
    result.stop();

    expect(req.cancelled).toBe(true);
    vi.advanceTimersByTime(60_000);
    http.expectNone(URL);
  });

  it('unsubscribe_DuringALaterBackoff_StopsTheRemainingRetries', () => {
    const result = getInto();
    fail(503);
    vi.advanceTimersByTime(500);
    fail(503);
    vi.advanceTimersByTime(300); // inside the second backoff (1000 ms)
    result.stop();
    vi.advanceTimersByTime(60_000);

    http.expectNone(URL);
  });
});
