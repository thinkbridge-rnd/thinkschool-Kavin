import { HttpErrorResponse, HttpInterceptorFn } from '@angular/common/http';
import { retry, throwError, timer } from 'rxjs';

// Wait before retry 1, 2 and 3. Three retries means at most four attempts in total.
export const RETRY_DELAYS_MS: readonly number[] = [500, 1000, 2000];

// 0 = the request never got an answer (network failure), 502/503 = a gateway or the service is
// temporarily down. 504 is excluded on purpose: the BFF only sends it after waiting its whole
// upstream timeout (60 s), so repeating it just multiplies a minute-long wait. No 4xx is retried:
// that is a deliberate policy of this client, not a rule of
// HTTP (a 429 or 408 can be transient). The Quotes API never sends those, so nothing is lost today;
// revisit the list, honouring Retry-After, if it ever does. 500 is excluded on purpose too: it
// usually means a bug, which repeating will not fix.
const TRANSIENT_STATUSES: ReadonlySet<number> = new Set([0, 502, 503]);

function isTransientFailure(error: unknown): boolean {
  return error instanceof HttpErrorResponse && TRANSIENT_STATUSES.has(error.status);
}

// Only GET is retried: it is safe to repeat. POST, PUT, PATCH and DELETE may already have changed
// data on the server, and this API has no idempotency key, so repeating them could duplicate work.
// This must stay the last interceptor in the list so it sees the original HttpErrorResponse.
// Unsubscribing (switchMap, takeUntilDestroyed) cancels both the pending request and the timer.
export const retryInterceptor: HttpInterceptorFn = (request, next) => {
  if (request.method !== 'GET') {
    return next(request);
  }
  return next(request).pipe(
    retry({
      count: RETRY_DELAYS_MS.length,
      delay: (error: unknown, retryCount: number) =>
        isTransientFailure(error)
          ? timer(RETRY_DELAYS_MS[retryCount - 1])
          : throwError(() => error),
    }),
  );
};
