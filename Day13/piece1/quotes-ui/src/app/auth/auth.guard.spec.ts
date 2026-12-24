import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Component, provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { RouterTestingHarness } from '@angular/router/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { authGuard } from './auth.guard';
import { AuthService, LOGIN_URL } from './auth.service';

// The access token is a fake placeholder, not a real JWT. HTTP is mocked.
const FAKE_TOKEN = 'fake-access-token-for-tests';

@Component({ template: 'protected' })
class Protected {}
@Component({ template: 'login' })
class Login {}

describe('authGuard', () => {
  let http: HttpTestingController;
  let auth: AuthService;
  let router: Router;
  let harness: RouterTestingHarness;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter([
          { path: 'quotes/:id', canActivate: [authGuard], component: Protected },
          { path: 'login', component: Login },
        ]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    router = TestBed.inject(Router);
    harness = await RouterTestingHarness.create();
  });

  afterEach(() => {
    auth.logout();
    http.verify();
    vi.useRealTimers();
  });

  function signIn(expiresIn = 900): void {
    auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
    http
      .expectOne(LOGIN_URL)
      .flush({ access_token: FAKE_TOKEN, refresh_token: 'ignored', expires_in: expiresIn });
  }

  it('canActivate_SignedIn_AllowsNavigation', async () => {
    signIn();

    await harness.navigateByUrl('/quotes/5', Protected);

    expect(router.url).toBe('/quotes/5');
  });

  it('canActivate_Anonymous_RedirectsToLoginWithReturnUrl', async () => {
    await harness.navigateByUrl('/quotes/5');

    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F5');
  });

  it('canActivate_Anonymous_KeepsTheQueryStringInReturnUrl', async () => {
    await harness.navigateByUrl('/quotes/5?from=search');

    const url = router.parseUrl(router.url);
    expect(url.queryParams['returnUrl']).toBe('/quotes/5?from=search');
  });

  it('canActivate_ExpiredToken_RedirectsToLoginAndMarksTheSessionExpired', async () => {
    vi.useFakeTimers({ toFake: ['Date'] }); // only the clock; the real expiry timer never fires
    signIn(900);
    vi.setSystemTime(Date.now() + 901_000);

    await harness.navigateByUrl('/quotes/5');

    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F5');
    expect(auth.signedIn()).toBe(false);
    expect(auth.sessionExpired()).toBe(true);
  });

  it('canActivate_TokenStillValidJustBeforeExpiry_AllowsNavigation', async () => {
    vi.useFakeTimers({ toFake: ['Date'] });
    signIn(900);
    vi.setSystemTime(Date.now() + 899_000);

    await harness.navigateByUrl('/quotes/5', Protected);

    expect(router.url).toBe('/quotes/5');
  });

  it('canActivate_AfterSignOut_RedirectsToLogin', async () => {
    signIn();
    auth.logout();

    await harness.navigateByUrl('/quotes/5');

    expect(router.url).toBe('/login?returnUrl=%2Fquotes%2F5');
  });
});
