import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, Routes, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { type Mock, afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { routes } from './app.routes';
import { AuthService, LOGIN_URL } from './auth/auth.service';
import { API_INTERCEPTORS } from './http/api-interceptors';
import { Quote } from './quotes/quote.model';

// The REAL route table, guard, pages and interceptor chain, with only HTTP mocked. The token is
// a fake placeholder, not a real JWT.
const FAKE_TOKEN = 'fake-access-token-for-tests';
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

describe('application routes', () => {
  let http: HttpTestingController;
  let router: Router;
  let auth: AuthService;
  let harness: RouterTestingHarness;
  let detailChunkLoads: Mock<() => void>;

  beforeEach(async () => {
    // Wrap the detail route's loadComponent so the test can see WHEN its chunk is requested.
    detailChunkLoads = vi.fn<() => void>();
    const testRoutes: Routes = routes.map((route) => {
      if (route.path !== 'quotes/:id') {
        return route;
      }
      const original = route.loadComponent as () => Promise<unknown>;
      return {
        ...route,
        loadComponent: () => {
          detailChunkLoads();
          return original();
        },
      } as Routes[number];
    });
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(withInterceptors([...API_INTERCEPTORS])),
        provideHttpClientTesting(),
        provideRouter(testRoutes),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    auth = TestBed.inject(AuthService);
    harness = await RouterTestingHarness.create();
  });

  afterEach(() => {
    auth.logout();
    http.verify();
  });

  const el = (): HTMLElement => harness.routeNativeElement as HTMLElement;
  const settle = (): Promise<void> => harness.fixture.whenStable();
  const listReq = (): TestRequest => http.expectOne((r) => r.url === '/api/quotes');
  const noDetailRequests = (): void => http.expectNone((r) => /^\/api\/quotes\/[^/]+$/.test(r.url));

  function signIn(expiresIn = 900): void {
    auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
    http
      .expectOne(LOGIN_URL)
      .flush({ access_token: FAKE_TOKEN, refresh_token: 'ignored', expires_in: expiresIn });
  }

  async function submitLoginForm(): Promise<void> {
    const set = (selector: string, value: string): void => {
      const input = el().querySelector<HTMLInputElement>(selector)!;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    set('input[type="email"]', 'person@example.test');
    set('input[type="password"]', 'not-a-real-password');
    el().querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle();
    http
      .expectOne(LOGIN_URL)
      .flush({ access_token: FAKE_TOKEN, refresh_token: 'ignored', expires_in: 900 });
    await settle();
  }

  // ---- redirect and public list ----
  it('root_EmptyPath_RedirectsToQuotes', async () => {
    await harness.navigateByUrl('/');
    listReq().flush(QUOTES);

    expect(router.url).toBe('/quotes');
  });

  it('quotes_Anonymous_ShowsTheListWithoutSigningIn', async () => {
    await harness.navigateByUrl('/quotes');
    listReq().flush(QUOTES);
    await settle();

    expect(router.url).toBe('/quotes');
    expect(el().querySelectorAll('.card .author').length).toBe(2);
  });

  it('quotes_Cards_AreRealLinksToTheNumericIdRoute', async () => {
    await harness.navigateByUrl('/quotes');
    listReq().flush(QUOTES);
    await settle();

    const links = [...el().querySelectorAll<HTMLAnchorElement>('a.card-hit')];
    expect(links.map((a) => a.getAttribute('href'))).toEqual(['/quotes/1', '/quotes/2']);
    expect(links[0].getAttribute('aria-label')).toBe('Open quote by Ada Lovelace');
  });

  // ---- guard + lazy loading ----
  it('detailRoute_Anonymous_RedirectsToLoginWithoutLoadingTheChunkOrCallingTheApi', async () => {
    await harness.navigateByUrl('/quotes/5');
    await settle();

    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F5');
    expect(detailChunkLoads).not.toHaveBeenCalled();
    noDetailRequests();
    expect(el().textContent).toContain('Sign in to view this page.');
  });

  it('detailRoute_SignedIn_LoadsTheChunkOnceAndCallsTheExactEndpoint', async () => {
    signIn();

    await harness.navigateByUrl('/quotes/2');
    await settle();

    expect(detailChunkLoads).toHaveBeenCalledTimes(1);
    http.expectOne('/api/quotes/2').flush(QUOTES[1]);
    await settle();
    expect(el().querySelector('.detail-author')?.textContent).toContain('Grace Hopper');
  });

  it('listRoute_Visited_DoesNotLoadTheDetailChunk', async () => {
    await harness.navigateByUrl('/quotes');
    listReq().flush(QUOTES);
    await settle();

    expect(detailChunkLoads).not.toHaveBeenCalled();
  });

  it('detailRoute_SignedInWithInvalidId_ShowsInvalidStateAndSendsNoRequest', async () => {
    signIn();

    await harness.navigateByUrl('/quotes/0');
    await settle();

    noDetailRequests();
    expect(el().textContent).toContain("isn't a valid quote link");
  });

  it('detailRoute_Missing_ShowsNotFoundState', async () => {
    signIn();

    await harness.navigateByUrl('/quotes/404404');
    http.expectOne('/api/quotes/404404').flush(null, { status: 404, statusText: 'Not Found' });
    await settle();

    expect(el().textContent).toContain('Quote not found');
  });

  it('detailRoute_TokenExpiresBeforeNavigation_RedirectsToLoginWithExpiredNotice', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    try {
      signIn(900);
      vi.setSystemTime(Date.now() + 901_000);

      await harness.navigateByUrl('/quotes/5');
      await settle();

      expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F5');
      expect(el().textContent).toContain('Your session expired');
      noDetailRequests();
    } finally {
      vi.useRealTimers();
    }
  });

  // ---- login return navigation ----
  it('login_AfterGuardRedirect_ReturnsToTheRequestedQuote', async () => {
    await harness.navigateByUrl('/quotes/5');
    await settle();

    await submitLoginForm();

    expect(router.url).toBe('/quotes/5');
    http.expectOne('/api/quotes/5').flush({
      id: 5,
      author: 'Edsger Dijkstra',
      text: 'Simplicity is prerequisite for reliability.',
    });
    await settle();
    expect(el().querySelector('.detail-author')?.textContent).toContain('Edsger Dijkstra');
  });

  it('login_Success_ReplacesTheLoginEntryInHistory', async () => {
    await harness.navigateByUrl('/quotes/5');
    await settle();
    const replace = vi.spyOn(router, 'navigateByUrl');

    await submitLoginForm();

    expect(replace).toHaveBeenCalledWith('/quotes/5', { replaceUrl: true });
    http.expectOne('/api/quotes/5').flush(QUOTES[0]);
  });

  it.each([
    ['absolute url', 'https://evil.example/phish'],
    ['protocol-relative', '//evil.example'],
    ['login loop', '/login?returnUrl=/login'],
    ['script scheme', 'javascript:alert(1)'],
  ])('login_UnsafeReturnUrl_%s_GoesToTheQuotesListInstead', async (_name, unsafe) => {
    await harness.navigateByUrl(`/login?returnUrl=${encodeURIComponent(unsafe)}`);
    await settle();
    expect(el().textContent).not.toContain('Sign in to view this page.');

    await submitLoginForm();
    listReq().flush(QUOTES);

    expect(router.url).toBe('/quotes');
  });

  it('login_NoReturnUrl_GoesToTheQuotesList', async () => {
    await harness.navigateByUrl('/login');
    await settle();

    await submitLoginForm();
    listReq().flush(QUOTES);

    expect(router.url).toBe('/quotes');
  });

  it('login_WrongPassword_StaysOnLoginAndKeepsTheReturnUrl', async () => {
    await harness.navigateByUrl('/quotes/5');
    await settle();
    const set = (selector: string, value: string): void => {
      const input = el().querySelector<HTMLInputElement>(selector)!;
      input.value = value;
      input.dispatchEvent(new Event('input'));
    };
    set('input[type="email"]', 'person@example.test');
    set('input[type="password"]', 'wrong');
    el().querySelector('form')!.dispatchEvent(new Event('submit'));
    await settle();

    http.expectOne(LOGIN_URL).flush(null, { status: 401, statusText: 'Unauthorized' });
    await settle();

    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F5');
    expect(el().querySelector('[role="alert"]')?.textContent).toContain(
      'email or password is incorrect',
    );
    expect(auth.signedIn()).toBe(false);
  });

  it('login_AlreadySignedIn_ContinuesToTheReturnUrlWithoutShowingTheForm', async () => {
    signIn();

    await harness.navigateByUrl('/login?returnUrl=%2Fquotes%2F7');
    await settle();

    expect(router.url).toBe('/quotes/7');
    http.expectOne('/api/quotes/7').flush({ id: 7, author: 'A', text: 'T' });
  });

  // ---- unknown routes ----
  it.each(['/nope', '/quotes/1/extra', '/login/extra', '/Quotes'])(
    'unknownRoute_%s_ShowsTheFriendlyNotFoundPage',
    async (url) => {
      await harness.navigateByUrl(url);
      await settle();

      expect(el().querySelector('h1')?.textContent).toBe('Page not found');
      expect(el().querySelector('a[href="/quotes"]')).not.toBeNull();
      noDetailRequests();
    },
  );

  // ---- list state across navigation ----
  it('listRoute_ReturningFromDetail_KeepsSearchTermAndShowsCachedListWhileRevalidating', async () => {
    signIn();
    await harness.navigateByUrl('/quotes');
    listReq().flush(QUOTES);
    await settle();
    const search = el().querySelector<HTMLInputElement>('#search')!;
    search.value = 'grace';
    search.dispatchEvent(new Event('input'));
    await settle();
    expect(el().querySelectorAll('.card .author').length).toBe(1);

    el().querySelector<HTMLAnchorElement>('a.card-hit')!.click(); // opens quote 2 (the only match)
    await settle();
    http.expectOne('/api/quotes/2').flush(QUOTES[1]);
    await settle();
    expect(router.url).toBe('/quotes/2');

    await harness.navigateByUrl('/quotes');
    await settle();

    expect(el().querySelector<HTMLInputElement>('#search')!.value).toBe('grace');
    expect(el().querySelectorAll('.card .author').length).toBe(1); // shown at once, no skeleton
    expect(el().querySelector('.skeleton')).toBeNull();
    listReq().flush(QUOTES); // and still revalidated against the API
    await settle();
    expect(el().querySelectorAll('.card .author').length).toBe(1);
  });
});
