import { HttpInterceptorFn } from '@angular/common/http';
import { catchError, throwError } from 'rxjs';
import { toApiError } from './api-error';

// Turns the final HTTP failure into one typed ApiError. It must sit BEFORE the retry interceptor
// in the registration list (see api-interceptors.ts): responses travel back through the list in
// reverse, so only then does it see the failure after the retries are used up, and only once.
export const errorInterceptor: HttpInterceptorFn = (request, next) =>
  next(request).pipe(catchError((error: unknown) => throwError(() => toApiError(error))));
