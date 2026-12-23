import { HttpInterceptorFn } from '@angular/common/http';
import { authInterceptor } from '../auth/auth.interceptor';
import { errorInterceptor } from './error.interceptor';
import { retryInterceptor } from './retry.interceptor';

// Requests go through this list first to last; responses and errors come back last to first.
//   request : auth -> error -> retry -> network
//   failure : network -> retry (repeats transient GET failures) -> error (maps once) -> auth
// So retry is last: it receives the raw HttpErrorResponse. Putting error after retry would map
// every failed attempt first and hide the status from retry.
export const API_INTERCEPTORS: readonly HttpInterceptorFn[] = [
  authInterceptor,
  errorInterceptor,
  retryInterceptor,
];
