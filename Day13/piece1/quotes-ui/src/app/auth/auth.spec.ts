import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { QuotesService } from '../quotes/quotes.service';
import { AuthService, LOGIN_URL } from './auth.service';
import { authInterceptor } from './auth.interceptor';

// All HTTP here is mocked with HttpTestingController: it proves what this client SENDS, not how the
// real API answers. The token string is a fake placeholder, not a real JWT.
const FAKE_TOKEN = 'fake-access-token-for-tests';
const LOGIN = { email: 'person@example.test', password: 'not-a-real-password' };

describe('AuthService and authInterceptor (mocked HTTP)', () => {
  let http: HttpTestingController;
  let auth: AuthService;
  let client: HttpClient;

  beforeEach(() => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    client = TestBed.inject(HttpClient);
  });

  afterEach(() => {
    auth.logout();
    http.verify();
    vi.useRealTimers();
  });

  function signIn(expiresIn = 900): void {
    auth.login(LOGIN).subscribe();
    http.expectOne(LOGIN_URL).flush({ access_token: FAKE_TOKEN, refresh_token: 'ignored', expires_in: expiresIn });
  }

  it('login_Credentials_PostsExactlyEmailAndPasswordToTheLoginEndpoint', () => {
    auth.login(LOGIN).subscribe();

    const req = http.expectOne('/api/auth/login');
    expect(req.request.method).toBe('POST');
    expect(Object.keys(req.request.body as object).sort()).toEqual(['email', 'password']);
    expect(req.request.body).toEqual(LOGIN);
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush({ access_token: FAKE_TOKEN, refresh_token: 'x', expires_in: 900 });
  });

  it('login_Success_SignsInAndKeepsTheTokenOnlyInMemory', () => {
    const storageSet = vi.spyOn(Storage.prototype, 'setItem');
    signIn();

    expect(auth.signedIn()).toBe(true);
    expect(auth.accessToken()).toBe(FAKE_TOKEN);
    expect(storageSet).not.toHaveBeenCalled();
    expect(localStorage.length).toBe(0);
    expect(sessionStorage.length).toBe(0);
    expect(document.cookie).toBe('');
    storageSet.mockRestore();
  });

  it.each([
    ['empty object', {}],
    ['null', null],
    ['missing expiry', { access_token: FAKE_TOKEN }],
    ['zero expiry', { access_token: FAKE_TOKEN, expires_in: 0 }],
    ['non-string token', { access_token: 5, expires_in: 900 }],
  ])('login_UnexpectedBody_%s_FailsAndStaysSignedOut', (_name, body) => {
    let failed = false;
    auth.login(LOGIN).subscribe({ error: () => (failed = true) });
    http.expectOne(LOGIN_URL).flush(body);

    expect(failed).toBe(true);
    expect(auth.signedIn()).toBe(false);
  });

  it('login_401_StaysSignedOutAndPropagatesTheError', () => {
    let status = 0;
    auth.login(LOGIN).subscribe({ error: (e: { status: number }) => (status = e.status) });
    http.expectOne(LOGIN_URL).flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(status).toBe(401);
    expect(auth.signedIn()).toBe(false);
  });

  it('interceptor_PostToQuotes_AttachesBearerToken', () => {
    signIn();
    TestBed.inject(QuotesService).createQuote({ author: 'A', text: 'T' }).subscribe();

    const req = http.expectOne('/api/quotes');
    expect(req.request.headers.get('Authorization')).toBe(`Bearer ${FAKE_TOKEN}`);
    req.flush({ id: 1, author: 'A', text: 'T' }, { status: 201, statusText: 'Created' });
  });

  it('interceptor_NotSignedIn_SendsNoAuthorizationHeader', () => {
    client.post('/api/quotes', {}).subscribe({ error: () => undefined });
    const req = http.expectOne('/api/quotes');
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush(null, { status: 401, statusText: 'Unauthorized' });
  });

  it.each([
    ['GET list', 'GET', '/api/quotes'],
    ['GET detail', 'GET', '/api/quotes/3'],
  ])('interceptor_%s_NeverCarriesTheToken_SoAnonymousBrowsingStaysAnonymous', (_n, method, url) => {
    signIn();
    client.request(method, url).subscribe();
    const req = http.expectOne(url);
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush([]);
  });

  it.each([
    ['another origin', 'https://example.com/api/quotes'],
    ['another origin with credentials-like host', 'https://api.example.com@evil.test/api/quotes'],
    ['protocol-relative URL', '//evil.test/api/quotes'],
    ['same origin outside /api/', '/not-api/quotes'],
    ['a look-alike prefix', '/apiary/quotes'],
    ['the login endpoint itself', '/api/auth/login'],
    ['the refresh endpoint', '/api/auth/refresh'],
  ])('interceptor_Post_%s_DoesNotLeakTheToken', (_n, url) => {
    signIn();
    client.post(url, {}).subscribe();
    const req = http.expectOne(url);
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush({});
  });

  it('interceptor_401OnAuthorizedRequest_ExpiresTheSession', () => {
    signIn();
    client.post('/api/quotes', {}).subscribe({ error: () => undefined });
    http.expectOne('/api/quotes').flush(null, { status: 401, statusText: 'Unauthorized' });

    expect(auth.signedIn()).toBe(false);
    expect(auth.sessionExpired()).toBe(true);
    expect(auth.accessToken()).toBeNull();
  });

  it('interceptor_403_KeepsTheSession', () => {
    signIn();
    client.post('/api/quotes', {}).subscribe({ error: () => undefined });
    http.expectOne('/api/quotes').flush(null, { status: 403, statusText: 'Forbidden' });

    expect(auth.signedIn()).toBe(true);
    expect(auth.sessionExpired()).toBe(false);
  });

  it('logout_SignedIn_ClearsTheTokenAndFlags', () => {
    signIn();
    auth.logout();

    expect(auth.signedIn()).toBe(false);
    expect(auth.sessionExpired()).toBe(false);
    expect(auth.accessToken()).toBeNull();
    client.post('/api/quotes', {}).subscribe({ error: () => undefined });
    const req = http.expectOne('/api/quotes');
    expect(req.request.headers.has('Authorization')).toBe(false);
    req.flush(null, { status: 401, statusText: 'Unauthorized' });
  });

  it('expiry_TokenLifetimeElapses_SessionEndsWithoutAnyRequest', () => {
    vi.useFakeTimers();
    signIn(60);

    vi.advanceTimersByTime(59_000);
    expect(auth.signedIn()).toBe(true);
    vi.advanceTimersByTime(1_000);

    expect(auth.signedIn()).toBe(false);
    expect(auth.sessionExpired()).toBe(true);
  });

  it('accessToken_ClockPastExpiryBeforeTheTimerFires_ReturnsNullAndExpires', () => {
    vi.useFakeTimers();
    signIn(60);
    // A throttled background tab can run the timer late: the clock check covers that gap.
    vi.setSystemTime(Date.now() + 61_000);

    expect(auth.accessToken()).toBeNull();
    expect(auth.sessionExpired()).toBe(true);
  });

  it('login_AfterExpiry_ClearsTheExpiredFlag', () => {
    vi.useFakeTimers();
    signIn(60);
    vi.advanceTimersByTime(61_000);
    expect(auth.sessionExpired()).toBe(true);

    signIn();
    expect(auth.signedIn()).toBe(true);
    expect(auth.sessionExpired()).toBe(false);
  });

  it('anonymousGet_ListAndDetail_StillWorkWithTheInterceptorInstalled', () => {
    const service = TestBed.inject(QuotesService);
    let list: unknown;
    let detail: unknown;
    service.getQuotes(1, 20).subscribe((q) => (list = q));
    service.getQuoteById(5).subscribe((q) => (detail = q));

    http.expectOne((r) => r.url === '/api/quotes').flush([{ id: 1, author: 'A', text: 'T' }]);
    http.expectOne('/api/quotes/5').flush({ id: 5, author: 'B', text: 'U' });

    expect(list).toEqual([{ id: 1, author: 'A', text: 'T' }]);
    expect(detail).toEqual({ id: 5, author: 'B', text: 'U' });
  });
});
