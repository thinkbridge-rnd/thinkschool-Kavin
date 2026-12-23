import {
  HttpClient,
  HttpErrorResponse,
  HttpInterceptorFn,
  provideHttpClient,
  withInterceptors,
} from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { catchError, throwError } from 'rxjs';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { authInterceptor } from '../auth/auth.interceptor';
import { ApiError } from './api-error';
import { API_INTERCEPTORS } from './api-interceptors';
import { errorInterceptor } from './error.interceptor';
import { retryInterceptor } from './retry.interceptor';

// Regression tests for the REGISTRATION ORDER of the interceptors, which is where the original
// proposal went wrong (see Day15/piece1/REVIEW.md). Responses travel back through the list in
// reverse, so the interceptor registered last is the one closest to the network.
const URL = '/api/quotes?page=1&size=20';

function configure(interceptors: readonly HttpInterceptorFn[]): {
  http: HttpTestingController;
  client: HttpClient;
} {
  TestBed.configureTestingModule({
    providers: [
      provideZonelessChangeDetection(),
      provideHttpClient(withInterceptors([...interceptors])),
      provideHttpClientTesting(),
    ],
  });
  return { http: TestBed.inject(HttpTestingController), client: TestBed.inject(HttpClient) };
}

// A probe records what kind of error passes it, so a test can see WHERE mapping happens.
function probe(log: string[], name: string): HttpInterceptorFn {
  return (request, next) =>
    next(request).pipe(
      catchError((error: unknown) => {
        log.push(
          `${name}:${error instanceof ApiError ? 'ApiError' : error instanceof HttpErrorResponse ? `Http${error.status}` : 'other'}`,
        );
        return throwError(() => error);
      }),
    );
}

function subscribe(client: HttpClient, url = URL) {
  const values: unknown[] = [];
  const errors: unknown[] = [];
  client.get(url).subscribe({ next: (v) => values.push(v), error: (e: unknown) => errors.push(e) });
  return { values, errors };
}

describe('interceptor chain: production registration order', () => {
  afterEach(() => vi.useRealTimers());

  it('API_INTERCEPTORS_IsAuthThenErrorThenRetry', () => {
    expect([...API_INTERCEPTORS]).toEqual([authInterceptor, errorInterceptor, retryInterceptor]);
  });

  it('transient503_ThenSuccess_RetriesAndTheConsumerOnlySeesTheResponse', () => {
    vi.useFakeTimers();
    const { http, client } = configure(API_INTERCEPTORS);
    const result = subscribe(client);

    http.expectOne(URL).flush(null, { status: 503, statusText: 'Service Unavailable' });
    expect(result.errors).toEqual([]); // no error is shown during the retry
    vi.advanceTimersByTime(500);
    http.expectOne(URL).flush([{ id: 1, author: 'A', text: 'T' }]);

    expect(result.values).toEqual([[{ id: 1, author: 'A', text: 'T' }]]);
    expect(result.errors).toEqual([]);
    http.verify();
  });

  it('transient503_Exhausted_ProducesOneFinalTypedServerError', () => {
    vi.useFakeTimers();
    const { http, client } = configure(API_INTERCEPTORS);
    const result = subscribe(client);

    for (const delay of [0, 500, 1000, 2000]) {
      vi.advanceTimersByTime(delay);
      http.expectOne(URL).flush(null, { status: 503, statusText: 'Service Unavailable' });
    }

    expect(result.errors.length).toBe(1);
    const error = result.errors[0] as ApiError;
    expect(error).toBeInstanceOf(ApiError);
    expect(error.kind).toBe('server');
    expect(error.status).toBe(503);
    vi.advanceTimersByTime(60_000);
    http.verify(); // exactly four requests were made, no fifth
  });

  it('validation400_IsMappedImmediatelyWithoutRetry', () => {
    vi.useFakeTimers();
    const { http, client } = configure(API_INTERCEPTORS);
    const result = subscribe(client, '/api/quotes?page=0&size=20');

    http.expectOne('/api/quotes?page=0&size=20').flush(
      {
        title: 'One or more validation errors occurred.',
        status: 400,
        errors: { pagination: ['Invalid page or size.'] },
      },
      { status: 400, statusText: 'Bad Request' },
    );

    expect(result.errors.length).toBe(1);
    expect((result.errors[0] as ApiError).kind).toBe('validation');
    vi.advanceTimersByTime(60_000);
    http.verify(); // still only the one request
  });

  it('network0_ThenSuccess_Recovers', () => {
    vi.useFakeTimers();
    const { http, client } = configure(API_INTERCEPTORS);
    const result = subscribe(client);

    http.expectOne(URL).error(new ProgressEvent('error'));
    vi.advanceTimersByTime(500);
    http.expectOne(URL).flush([]);

    expect(result.values).toEqual([[]]);
    expect(result.errors).toEqual([]);
  });

  it('post503_IsNotRetriedAndIsMappedOnce', () => {
    vi.useFakeTimers();
    const { http, client } = configure(API_INTERCEPTORS);
    const errors: unknown[] = [];
    client.post('/api/quotes', {}).subscribe({ error: (e: unknown) => errors.push(e) });

    http.expectOne('/api/quotes').flush(null, { status: 503, statusText: 'Service Unavailable' });
    vi.advanceTimersByTime(60_000);

    expect(errors.length).toBe(1);
    expect(errors[0]).toBeInstanceOf(ApiError);
    http.verify();
  });

  it('mapping_HappensOnlyAfterRetriesAreUsedUp_NotOnIntermediateFailures', () => {
    vi.useFakeTimers();
    const log: string[] = [];
    // Probes sit at three points: next to the network (sees every attempt), between retry and
    // error (sees the outcome of the retrying), and outside everything (sees what the app gets).
    const [auth, error, retry] = API_INTERCEPTORS;
    const { http, client } = configure([
      auth,
      probe(log, 'outer'),
      error,
      probe(log, 'afterRetry'),
      retry,
      probe(log, 'network'),
    ]);
    subscribe(client);

    for (const delay of [0, 500, 1000, 2000]) {
      vi.advanceTimersByTime(delay);
      http.expectOne(URL).flush(null, { status: 503, statusText: 'Service Unavailable' });
    }

    expect(log).toEqual([
      'network:Http503',
      'network:Http503',
      'network:Http503',
      'network:Http503', // four raw failures, none mapped yet
      'afterRetry:Http503', // one failure leaves the retry interceptor, still raw
      'outer:ApiError', // mapped exactly once, at the very end
    ]);
  });
});

describe('interceptor chain: the originally proposed order (documented, kept as a guard)', () => {
  afterEach(() => vi.useRealTimers());

  // The first proposal registered [auth, retry, error]. The error interceptor is then closest to
  // the network, maps the first failure to an ApiError, and retry no longer sees an
  // HttpErrorResponse, so it cannot recognise the 503 and never retries.
  it('retryBeforeError_503_IsNotRetriedBecauseRetryOnlySeesTheMappedError', () => {
    vi.useFakeTimers();
    const { http, client } = configure([authInterceptor, retryInterceptor, errorInterceptor]);
    const result = subscribe(client);

    http.expectOne(URL).flush(null, { status: 503, statusText: 'Service Unavailable' });
    vi.advanceTimersByTime(60_000);

    expect(result.errors.length).toBe(1);
    expect(result.errors[0]).toBeInstanceOf(ApiError);
    http.verify(); // proves no retry request was ever sent
  });
});
