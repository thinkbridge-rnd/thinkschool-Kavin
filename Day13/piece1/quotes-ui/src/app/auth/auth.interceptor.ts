import { HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { toApiError } from '../http/api-error';
import { isTrustedApiUrl } from '../http/api-url';
import { AuthService } from './auth.service';

const SAFE_METHODS: ReadonlySet<string> = new Set(['GET', 'HEAD', 'OPTIONS']);
const API_PREFIX = '/api/';
const AUTH_PREFIX = '/api/auth/';

// The bearer token goes only to the configured API origin (the BFF in production, the page's own
// origin behind the dev proxy), under /api/, only
// on requests that change data, and never to the sign-in endpoints. A different origin, including
// a protocol-relative "//host/api/..." URL, resolves to another origin here and is left alone.
function isTrustedApiRequest(request: HttpRequest<unknown>): boolean {
  if (SAFE_METHODS.has(request.method)) {
    return false;
  }
  if (!isTrustedApiUrl(request.url)) {
    return false;
  }
  const { pathname } = new URL(request.url, window.location.origin);
  return pathname.startsWith(API_PREFIX) && !pathname.startsWith(AUTH_PREFIX);
}

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  // A caller that set its own Authorization header knows what it is doing: never overwrite it.
  if (!isTrustedApiRequest(request) || request.headers.has('Authorization')) {
    return next(request);
  }
  const auth = inject(AuthService);
  const token = auth.accessToken();
  if (token === null) {
    return next(request); // anonymous: the API answers 401 and the caller handles it
  }
  const authorized = request.clone({ setHeaders: { Authorization: `Bearer ${token}` } });
  return next(authorized).pipe(
    catchError((error: unknown) => {
      // 401 on a request that carried a token means it expired or was revoked. This interceptor is
      // outermost, so in the app the failure has already been mapped to an ApiError by then; in a
      // chain without the error interceptor it is still a raw HttpErrorResponse. toApiError
      // accepts both, so one check covers both.
      if (toApiError(error).kind === 'unauthorized') {
        auth.expireSession();
      }
      return throwError(() => error);
    }),
  );
};
