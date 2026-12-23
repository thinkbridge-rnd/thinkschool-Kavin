import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { API_INTERCEPTORS } from '../http/api-interceptors';
import { isApiError } from '../http/api-error';
import { authInterceptor } from './auth.interceptor';
import { AuthService, LOGIN_URL } from './auth.service';

// Focused Day 15 checks of the existing authInterceptor. HTTP is mocked: this proves what the
// client SENDS. The token is a fake placeholder, never a real JWT.
const FAKE_TOKEN = 'fake-access-token-for-tests';

describe('authInterceptor (Day 15 additions)', () => {
  let http: HttpTestingController;
  let auth: AuthService;
  let client: HttpClient;

  function configure(interceptors: Parameters<typeof withInterceptors>[0]): void {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(withInterceptors(interceptors)),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    client = TestBed.inject(HttpClient);
  }

  function signIn(): void {
    auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
    http
      .expectOne(LOGIN_URL)
      .flush({ access_token: FAKE_TOKEN, refresh_token: 'x', expires_in: 900 });
  }

  afterEach(() => {
    auth.logout();
    http.verify();
  });

  describe('alone', () => {
    beforeEach(() => configure([authInterceptor]));

    it.each(['POST', 'PUT', 'PATCH', 'DELETE'])(
      'interceptor_%s_ToProtectedApi_GetsExactlyOneBearerHeader',
      (method) => {
        signIn();
        client.request(method, '/api/quotes/1', { body: {} }).subscribe();

        const req = http.expectOne('/api/quotes/1');
        expect(req.request.headers.getAll('Authorization')).toEqual([`Bearer ${FAKE_TOKEN}`]);
        req.flush({});
      },
    );

    it.each(['POST', 'DELETE'])(
      'interceptor_%s_SignedOut_NeverSendsBearerNullOrUndefined',
      (method) => {
        client.request(method, '/api/quotes/1', { body: {} }).subscribe();

        const req = http.expectOne('/api/quotes/1');
        expect(req.request.headers.has('Authorization')).toBe(false);
        req.flush({});
      },
    );

    it('interceptor_ExplicitAuthorizationHeader_IsPreserved', () => {
      signIn();
      client
        .post('/api/quotes', {}, { headers: { Authorization: 'Bearer explicit-test-value' } })
        .subscribe();

      const req = http.expectOne('/api/quotes');
      expect(req.request.headers.getAll('Authorization')).toEqual(['Bearer explicit-test-value']);
      req.flush({});
    });

    it('interceptor_AuthorizedRequest_DoesNotMutateTheOriginalRequest', () => {
      signIn();
      client.post('/api/quotes', { author: 'A', text: 'T' }).subscribe();

      const req = http.expectOne('/api/quotes');
      // HttpRequest is immutable: the interceptor must have sent a clone, so the caller's
      // body object is untouched and only the clone carries the header.
      expect(req.request.body).toEqual({ author: 'A', text: 'T' });
      expect(req.request.headers.get('Authorization')).toBe(`Bearer ${FAKE_TOKEN}`);
      req.flush({});
    });
  });

  describe('inside the production chain', () => {
    beforeEach(() => configure([...API_INTERCEPTORS]));

    it('chain_401OnAuthorizedPost_ExpiresTheSessionEvenThoughTheErrorIsAlreadyMapped', () => {
      signIn();
      let received: unknown;
      client.post('/api/quotes', {}).subscribe({ error: (e: unknown) => (received = e) });
      http.expectOne('/api/quotes').flush(null, { status: 401, statusText: 'Unauthorized' });

      expect(isApiError(received) && received.kind).toBe('unauthorized');
      expect(auth.sessionExpired()).toBe(true);
      expect(auth.signedIn()).toBe(false);
    });

    it('chain_403OnAuthorizedPost_KeepsTheSession', () => {
      signIn();
      client.post('/api/quotes', {}).subscribe({ error: () => undefined });
      http.expectOne('/api/quotes').flush(null, { status: 403, statusText: 'Forbidden' });

      expect(auth.signedIn()).toBe(true);
    });

    it('chain_AnonymousGet_StillWorks', () => {
      let body: unknown;
      client.get('/api/quotes?page=1&size=20').subscribe((b) => (body = b));
      const req = http.expectOne('/api/quotes?page=1&size=20');
      expect(req.request.headers.has('Authorization')).toBe(false);
      req.flush([{ id: 1, author: 'A', text: 'T' }]);

      expect(body).toEqual([{ id: 1, author: 'A', text: 'T' }]);
    });
  });
});
