import { HttpErrorResponse, HttpInterceptorFn, HttpRequest } from '@angular/common/http';
import { inject } from '@angular/core';
import { catchError, throwError } from 'rxjs';
import { AuthService } from './auth.service';

const SAFE_METHODS: ReadonlySet<string> = new Set(['GET', 'HEAD', 'OPTIONS']);
const API_PREFIX = '/api/';
const AUTH_PREFIX = '/api/auth/';

// The bearer token goes only to this app's own API (same origin as the page, under /api/), only
// on requests that change data, and never to the sign-in endpoints. A different origin, including
// a protocol-relative "//host/api/..." URL, resolves to another origin here and is left alone.
function isTrustedApiRequest(request: HttpRequest<unknown>): boolean {
  if (SAFE_METHODS.has(request.method)) {
    return false;
  }
  let url: URL;
  try {
    url = new URL(request.url, window.location.origin);
  } catch {
    return false;
  }
  return (
    url.origin === window.location.origin &&
    url.pathname.startsWith(API_PREFIX) &&
    !url.pathname.startsWith(AUTH_PREFIX)
  );
}

export const authInterceptor: HttpInterceptorFn = (request, next) => {
  if (!isTrustedApiRequest(request)) {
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
      // 401 on a request that carried a token means it expired or was revoked.
      if (error instanceof HttpErrorResponse && error.status === 401) {
        auth.expireSession();
      }
      return throwError(() => error);
    }),
  );
};
