# Day 16 Piece 1: Routing, lazy loading, guards and view transitions

**Status:** implemented and verified **locally** (build, 475 unit/integration tests, mutation checks, automated
real-browser run against an isolated real API). **Manual browser verification: PARTIAL** (12 evidence items from Kavin's
own browser; several checklist rows still PENDING, see [MANUAL-TESTING.md](MANUAL-TESTING.md)). An independent review
led to two corrections, see [AGENT-REVIEW-AND-FIXES.md](AGENT-REVIEW-AND-FIXES.md). Not committed, not pushed, no PR. No GitHub CI run exists for this
change, so nothing here claims CI passed.

Branch `day16-piece1-routing-guards` · app `Day13/piece1/quotes-ui` (existing Angular 21 app, no new project).

## 1. Objective

Turn the single-page Quotes Explorer into a routed application: public lazy list, protected lazy detail, login
with a safe return URL, a friendly not-found page and route view transitions, without weakening Day 13-15
behaviour (signals, zoneless, forms, interceptors, typed errors).

## 2. Implementation summary

| URL | Page component (lazy chunk) | Access | Notes |
|---|---|---|---|
| `/` | none | n/a | redirects to `/quotes` |
| `/quotes` | `QuotesExplorer` | public | cards are real `routerLink` anchors to `/quotes/:id` |
| `/quotes/:id` | `QuoteDetailPage` | `authGuard` | `:id` validated before any HTTP call |
| `/login` | `LoginPage` | public | existing `SignInForm` + safe `returnUrl` |
| `**` | `NotFoundPage` | public | friendly page (still HTTP 200 from the host) |

* New shell `App` (header, skip link, `<router-outlet>`, focus moves to `<main>` after each navigation).
* The old in-page side panel (`QuoteDetailPanel`) is **replaced** by the routed detail page.
* `QuotesListState` (root, in memory) keeps the search term and last list so **Back** restores the list at once;
  the list still revalidates against the API on every visit.
* `withViewTransitions()` with a shared element name `quote-<id>` on the list card and the detail card.

## 3. Contract mismatches and findings (reported before implementing)

Verified against backend source and a live isolated API (`evidence/contract/live-api-probe.txt`):

1. **`GET /api/quotes` and `GET /api/quotes/{id}` are anonymous on the backend** (only POST/DELETE require
   authorization). The brief calls the detail route "protected": the guard is therefore **UX gating only, not a security
   boundary**. Backend behaviour was not changed, as instructed.
2. `{id:int}` route constraint: `abc`, `1.5`, `2147483648` and `99999999999999999999` never match the route and
   return an **empty 404**; `0` and `-1` also return 404. Valid range is therefore `1..2147483647`.
3. Server default page size is **10**; the UI explicitly requests `size=20` (unchanged from Day 13).
4. The auth interceptor adds the bearer token only to non-GET API calls, so detail GETs are sent without a token.
5. The token lives in memory only, so a **page refresh signs the user out**; refreshing `/quotes/5` lands on
   `/login?returnUrl=%2Fquotes%2F5` (by design from Day 14/15, documented, not changed).
6. **Pre-existing defect found and fixed:** with the Day 15 error interceptor active, a wrong password showed the generic
   "Sign-in did not work" instead of "email or password is incorrect" (`describeLoginError` only recognised a raw
   `HttpErrorResponse`). Fixed in `auth/sign-in-form.ts` via `toApiError`; caught by `app.routes.spec.ts`.

## 4. Key source files (all under `Day13/piece1/quotes-ui/src`)

| File | Role |
|---|---|
| `app/app.routes.ts` | route table, lazy `loadComponent`, guard, dynamic titles |
| `app/app.config.ts` | `provideRouter` + `withViewTransitions` + scroll restoration (no preloading) |
| `app/app.ts`, `app.html`, `app.css` | shell: header, skip link, outlet, focus management |
| `app/auth/auth.guard.ts` | functional `CanActivateFn` |
| `app/auth/return-url.ts` | open-redirect-safe `returnUrl` sanitizer |
| `app/auth/login-page.*` | `/login` page |
| `app/quotes/quote-id.ts` | `:id` validation (1..2147483647) |
| `app/quotes/quote-detail-page.*`, `quote-detail-state.ts` | detail page and its state union |
| `app/quotes/quotes-list-state.ts` | list state kept across navigation |
| `app/not-found-page.ts` | `**` page |
| `app/view-transitions.ts`, `styles.css` | reduced-motion skip + global transition CSS |
| `e2e/routing-browser.mjs` | automated Chrome run (not part of `ng test`) |

## 5. Code samples (copied from the source files)

### Route configuration (`app/app.routes.ts`)

```ts
import { Routes } from '@angular/router';
import { authGuard } from './auth/auth.guard';
import { parseQuoteId } from './quotes/quote-id';

const SITE_TITLE = 'Quotes Explorer';

// Every page is lazy loaded with loadComponent + a dynamic import(), so each becomes its own
// chunk fetched on first navigation. The list page sets its own title (it shows a live count).
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'quotes' },
  {
    path: 'quotes',
    loadComponent: () => import('./quotes/quotes-explorer').then((m) => m.QuotesExplorer),
  },
  {
    path: 'quotes/:id',
    canActivate: [authGuard],
    title: (route) => {
      const parsed = parseQuoteId(route.paramMap.get('id'));
      return parsed.valid
        ? `Quote #${parsed.id} · ${SITE_TITLE}`
        : `Invalid quote link · ${SITE_TITLE}`;
    },
    loadComponent: () => import('./quotes/quote-detail-page').then((m) => m.QuoteDetailPage),
  },
  {
    path: 'login',
    title: `Sign in · ${SITE_TITLE}`,
    loadComponent: () => import('./auth/login-page').then((m) => m.LoginPage),
  },
  {
    path: '**',
    title: `Page not found · ${SITE_TITLE}`,
    loadComponent: () => import('./not-found-page').then((m) => m.NotFoundPage),
  },
];
```

### Router setup (`app/app.config.ts`)

```ts
import {
  ApplicationConfig,
  provideBrowserGlobalErrorListeners,
  provideZonelessChangeDetection,
} from '@angular/core';
import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { provideRouter, withInMemoryScrolling, withViewTransitions } from '@angular/router';
import { routes } from './app.routes';
import { API_INTERCEPTORS } from './http/api-interceptors';
import { onViewTransitionCreated } from './view-transitions';

export const appConfig: ApplicationConfig = {
  providers: [
    provideBrowserGlobalErrorListeners(),
    provideZonelessChangeDetection(),
    provideHttpClient(withInterceptors([...API_INTERCEPTORS])),
    // No withPreloading(): the default is NoPreloading, so the protected detail chunk is only
    // fetched when someone navigates to it.
    provideRouter(
      routes,
      // withViewTransitions() wraps each navigation in document.startViewTransition(). Browsers
      // without it just navigate normally.
      withViewTransitions({ skipInitialTransition: true, onViewTransitionCreated }),
      // Restores scroll on Back/Forward and resets it to the top on a new navigation.
      withInMemoryScrolling({ scrollPositionRestoration: 'enabled' }),
    ),
  ],
};
```

### Auth guard (`app/auth/auth.guard.ts`)

```ts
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
```

### ID validation (`app/quotes/quote-id.ts`)

```ts
// QuoteResponse.Id is a C# int and the API route is "/api/quotes/{id:int}", so the largest id the
// backend can ever match is Int32.MaxValue. A value outside 1..MAX_QUOTE_ID can never name a quote.
export const MAX_QUOTE_ID = 2_147_483_647;

// Canonical positive decimal only: no sign, no leading zero ("007" and "0" are rejected), no
// whitespace, no exponent, no hex. One resource therefore has one URL.
const CANONICAL_POSITIVE_INTEGER = /^[1-9][0-9]{0,9}$/;

export type ParsedQuoteId =
  { readonly valid: true; readonly id: number } | { readonly valid: false };

// Validates the raw :id route parameter before any HTTP request is made. The parameter comes
// from the address bar, so it is untrusted input.
export function parseQuoteId(raw: string | null | undefined): ParsedQuoteId {
  if (typeof raw !== 'string' || !CANONICAL_POSITIVE_INTEGER.test(raw)) {
    return { valid: false };
  }
  const id = Number(raw);
  return id <= MAX_QUOTE_ID ? { valid: true, id } : { valid: false };
}
```

### Detail route component (`app/quotes/quote-detail-page.ts`)

```ts
import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import {
  Observable,
  Subject,
  catchError,
  combineLatest,
  map,
  of,
  startWith,
  switchMap,
} from 'rxjs';
import { toApiError } from '../http/api-error';
import { QuoteDetailState } from './quote-detail-state';
import { parseQuoteId } from './quote-id';
import { QuotesService } from './quotes.service';

const MISMATCH_MESSAGE =
  'The Quotes API sent back a different quote than the one you asked for. Please try again.';

// Routed detail page for /quotes/:id (lazy loaded, behind authGuard).
@Component({
  selector: 'app-quote-detail-page',
  imports: [RouterLink],
  templateUrl: './quote-detail-page.html',
  styleUrl: './quote-detail-page.css',
})
export class QuoteDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly quotes = inject(QuotesService);

  // "Try again" re-runs the request for the id currently in the URL, never a remembered one.
  private readonly retry$ = new Subject<void>();

  // paramMap re-emits when only :id changes (/quotes/1 -> /quotes/2 reuses this component), and
  // switchMap unsubscribes from the previous request, which cancels it at the HTTP layer. So a
  // slow response for the old id can never overwrite the state of the new one. Failures become
  // state values inside the inner stream, so the outer stream survives them.
  readonly state = toSignal(
    combineLatest([
      this.route.paramMap.pipe(map((params) => parseQuoteId(params.get('id')))),
      this.retry$.pipe(startWith(undefined)),
    ]).pipe(switchMap(([parsed]) => this.load(parsed))),
    { requireSync: true },
  );

  retry(): void {
    this.retry$.next();
  }

  private load(parsed: ReturnType<typeof parseQuoteId>): Observable<QuoteDetailState> {
    if (!parsed.valid) {
      return of({ kind: 'invalid' }); // zero HTTP requests for a malformed or out-of-range id
    }
    const { id } = parsed;
    return this.quotes.getQuoteById(id).pipe(
      // A 200 whose id is not the one requested is a contract violation, not a 404 and not worth
      // retrying automatically. Show a friendly error (with the manual Try again button) and never
      // render the quote, so the URL, title and content can never disagree.
      map((quote): QuoteDetailState =>
        quote.id === id
          ? { kind: 'success', quote }
          : { kind: 'error', id, message: MISMATCH_MESSAGE },
      ),
      catchError((error: unknown) => {
        const apiError = toApiError(error);
        return of<QuoteDetailState>(
          apiError.kind === 'not-found'
            ? { kind: 'not-found', id }
            : { kind: 'error', id, message: apiError.userMessage },
        );
      }),
      startWith<QuoteDetailState>({ kind: 'loading', id }),
    );
  }
}
```

### Safe return URL (`app/auth/return-url.ts`)

```ts
export const DEFAULT_RETURN_URL = '/quotes';

const MAX_LENGTH = 2048;
// Parsed against a throwaway origin: if the result points anywhere else, the input was not a
// same-origin path.
const PROBE_ORIGIN = 'https://return-url.invalid';
// ASCII control characters (tab, CR, LF, ...) are stripped by URL parsers and have been used to
// smuggle "/\t/evil.example" past naive "starts with /" checks.
const CONTROL_CHARACTERS = /[\u0000-\u001f\u007f]/;

// The returnUrl query parameter is attacker-controllable (anyone can send a link such as
// /login?returnUrl=https://evil.example). Only an internal absolute path is accepted, and never
// the login page itself (that would loop). Everything else falls back to the quotes list.
export function sanitizeReturnUrl(raw: unknown): string {
  if (typeof raw !== 'string' || raw.length === 0 || raw.length > MAX_LENGTH) {
    return DEFAULT_RETURN_URL;
  }
  if (!raw.startsWith('/') || raw.startsWith('//') || raw.includes('\\')) {
    return DEFAULT_RETURN_URL;
  }
  if (CONTROL_CHARACTERS.test(raw)) {
    return DEFAULT_RETURN_URL;
  }
  let parsed: URL;
  try {
    parsed = new URL(raw, PROBE_ORIGIN);
  } catch {
    return DEFAULT_RETURN_URL;
  }
  if (parsed.origin !== PROBE_ORIGIN) {
    return DEFAULT_RETURN_URL;
  }
  if (parsed.pathname === '/login' || parsed.pathname.startsWith('/login/')) {
    return DEFAULT_RETURN_URL;
  }
  return raw;
}
```

## 6. Existing tests that changed (nothing deleted silently)

Baseline on this branch before changes: **389 tests, 14 files** (all passing). Now: **475 tests, 20 files**.
389 - 45 removed + 131 added = 475 (114 in the first pass, 17 more in the review corrections).

* **45 removed**: 43 in `quotes-detail.spec.ts` (45 -> 2) and 2 in `quotes-explorer.http.spec.ts` (11 -> 9). They tested
  the in-page side panel (open/close, Escape, focus return, panel refresh and revalidation). That component no longer
  exists by design. The behaviours that still apply (exact endpoint, loading, success, long text, 404, 500, network,
  retry, stale-response ordering, cancel on destroy, retry-backoff cancellation) are re-tested against the routed page in
  `quote-detail-page.spec.ts`. Panel-only behaviours (Escape closes, focus return to card, panel refresh button,
  filtering while open) have no routed equivalent and are not claimed.
* **Edited, assertions unchanged**: `quotes-explorer.spec.ts`, `quotes-explorer.http.spec.ts`,
  `quote-create.spec.ts` now provide `provideRouter([])` (cards render `routerLink`). Refresh-button selector moved
  from `.nav .icon-btn` to `button[aria-label="Refresh quotes"]` (the button moved from the header into the hero).
* **One assertion rewritten**: `regression_SearchAndDetailStillWorkWithTheCreateButtonPresent` asserted the panel opened;
  it now asserts the filtered card links to `/quotes/2` (opening is covered in `app.routes.spec.ts`).
* **131 added**: `quote-id.spec` 22, `return-url.spec` 23, `auth.guard.spec` 6, `quote-detail-page.spec` 40 (32 + 8
  response-id contract tests), `app.routes.spec` 23, `app.spec` 17 (8 + 9 active-link tests).

## 7. Results (local)

See [VERIFICATION.md](VERIFICATION.md) for the full output. Summary: production build OK (initial 278.91 kB, was
311.95 kB); 475/475 tests pass; 10/10 targeted mutants killed; automated Chrome run 39/39 (re-run after the
corrections). Section 9 of VERIFICATION.md has the after-correction numbers.

## 7b. Corrections after independent review (details in AGENT-REVIEW-AND-FIXES.md)

* **B1** `Quotes` nav link was `aria-current="page"` on `/quotes/1`. Fixed with exact path matching (query string and
  fragment still ignored).
* **A1** the detail page rendered whatever `id` the response carried. It now shows a friendly error (not 404, no
  automatic retry, Try again available) when the response id differs from the requested id. This was an **untested
  frontend assumption**; the real API returns matching ids (verified), so no live backend defect was observed.
* The code samples in section 5 were regenerated from the source files: the first version of this README had a stray
  extra first letter on several samples (for example `iimport`), which was a documentation defect, now fixed and
  verified against the sources.

## 8. Verification commands

```powershell
cd Day13\piece1\quotes-ui
npm ci
npx ng build --configuration production
npx ng test --watch=false
# optional automated browser run (needs an API + dev server, see MANUAL-TESTING.md and VERIFICATION.md)
```

## 9. Known limitations

* The guard cannot protect data: the backend GETs are anonymous. If detail must be private, the backend needs
  `RequireAuthorization` (out of scope here; would also be a breaking API change).
* In-memory token: refresh signs out. No refresh-token flow in the UI.
* The list cache is per tab and in memory; it is revalidated, never trusted.
* `**` serves the friendly page with HTTP 200 (single-page app host).
* Firefox support for view transitions depends on version; unsupported browsers navigate without animation (tested by
  removing the API in Chrome, not on real Firefox/Safari).
* Browser Back restores list scroll position, search text and card count (automated Chrome check, see
  AGENT-REVIEW-AND-FIXES.md section 9); the position restored is the one at the moment of leaving. Not checked
  manually, and not in Firefox or Safari.
* An intermittent axe `region` (moderate) result was seen once on the login page in one automated run and did not
  reproduce in the next three; root cause not identified.

## 10. What I learned

I learned how Angular routing works and how route parameters connect the frontend to my existing Quotes API. I also
learned how lazy loading helps load a component only when it is needed.

During manual verification, I used Chrome DevTools to understand when JavaScript chunks and API requests were loaded. I
also understood the difference between an invalid ID and a valid ID that does not exist in the database.

One important thing I learned was that even when all the existing tests pass, AI-generated code can still contain
incorrect assumptions. Reviewing the code and asking the agent to write failing regression tests helped me understand
the importance of verifying its implementation.

## 11. What would break this

* Changing `Document`-level `view-transition-name` to a non-unique value (two elements with the same name abort the
  transition).
* Adding `withPreloading(PreloadAllModules)` to `provideRouter`: the protected chunk would be fetched for anonymous users.
* Importing `QuoteDetailPage` statically anywhere (it would move into the initial bundle).
* Loosening `parseQuoteId` or removing `sanitizeReturnUrl`: invalid ids reach the API; `?returnUrl=` becomes an open redirect.
* Reading the token with `signedIn()` instead of `accessToken()` in the guard: an expired token still passes.
* Making the API's GET endpoints require a token without also sending the token on GETs from the auth interceptor.

If my backend changes the detail endpoint from `/api/quotes/{id}`, the Angular service will continue calling the old
endpoint until I update it. If the API renames the `id` field or changes its data type from an integer to a GUID, the
existing route validation, quote links and response ID checks will also need to be updated.

I would update the API service, model, validation and contract tests together to keep the frontend and backend
consistent.
