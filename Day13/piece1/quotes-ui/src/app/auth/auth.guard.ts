import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { AuthService } from './auth.service';

// Gates a route on the credentials AuthService already holds. accessToken() re-checks the token's
// lifetime against the clock, so an expired token is treated as no token (and flips
// sessionExpired, which the login page uses to explain the redirect).
//
// This is a navigation convenience, not a security boundary: the code and the in-memory token are
// in the browser, so only the API's own authorization protects data. (GET /api/quotes/{id} is
// anonymous on the backend today; this guard does not change that.)
export const authGuard: CanActivateFn = (_route, state) => {
  const auth = inject(AuthService);
  if (auth.accessToken() !== null) {
    return true;
  }
  // state.url is the URL being attempted; login sanitizes it again before using it.
  return inject(Router).createUrlTree(['/login'], { queryParams: { returnUrl: state.url } });
};
