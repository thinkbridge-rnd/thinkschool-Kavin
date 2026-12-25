import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { Router, Routes, provideRouter } from '@angular/router';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { App } from './app';
import { AuthService, LOGIN_URL } from './auth/auth.service';
import { NotFoundPage } from './not-found-page';

// The shell is tested with cheap stand-in pages: page behaviour is covered elsewhere.
const testRoutes: Routes = [
  { path: 'quotes', component: NotFoundPage },
  { path: 'quotes/:id', component: NotFoundPage },
  { path: 'login', component: NotFoundPage },
];

describe('App shell', () => {
  let fixture: ComponentFixture<App>;
  let router: Router;
  let auth: AuthService;
  let http: HttpTestingController;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(),
        provideHttpClientTesting(),
        provideRouter(testRoutes),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    router = TestBed.inject(Router);
    auth = TestBed.inject(AuthService);
    fixture = TestBed.createComponent(App);
    document.body.appendChild(fixture.nativeElement); // focus() only works on attached elements
    await router.navigateByUrl('/quotes');
    await fixture.whenStable();
  });

  afterEach(() => {
    auth.logout();
    fixture.nativeElement.remove();
    http.verify();
  });

  const el = (): HTMLElement => fixture.nativeElement;
  const links = (): string[] =>
    [...el().querySelectorAll('nav a, nav button:not(.refresh-btn)')].map((n) => n.textContent!.trim());

  function signIn(): void {
    auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
    http
      .expectOne(LOGIN_URL)
      .flush({ access_token: 'fake-access-token-for-tests', refresh_token: 'x', expires_in: 900 });
  }

  it('nav_SignedOut_OffersSignInLinkThatReturnsToTheCurrentPage', async () => {
    await router.navigateByUrl('/quotes/5');
    await fixture.whenStable();

    expect(links()).toEqual(['Quotes', 'Sign in']);
    const signInLink = el().querySelector<HTMLAnchorElement>('a[href^="/login"]')!;
    expect(decodeURIComponent(signInLink.getAttribute('href')!)).toBe('/login?returnUrl=/quotes/5');
  });

  it('nav_SignedIn_OffersSignOutInsteadOfSignIn', async () => {
    signIn();
    await fixture.whenStable();

    expect(links()).toEqual(['Quotes', 'Sign out']);
  });

  it('signOut_OnAProtectedPage_ClearsCredentialsAndLeavesForTheList', async () => {
    signIn();
    await router.navigateByUrl('/quotes/5');
    await fixture.whenStable();

    el().querySelector<HTMLButtonElement>('nav button')!.click();
    await fixture.whenStable();

    expect(auth.signedIn()).toBe(false);
    expect(auth.accessToken()).toBeNull();
    expect(router.url).toBe('/quotes');
  });

  it('nav_CurrentSection_IsMarkedWithAriaCurrent', () => {
    expect(el().querySelector('nav a[aria-current="page"]')?.textContent?.trim()).toBe('Quotes');
  });

  const current = (): Element[] => [...el().querySelectorAll('nav a[aria-current]')];
  const activeLinks = (): Element[] => [...el().querySelectorAll('nav a.active')];

  it.each(['/quotes/1', '/quotes/2', '/quotes/2147483647', '/quotes/abc'])(
    'nav_OnDetailRoute_%s_QuotesIsNotMarkedCurrent',
    async (url) => {
      await router.navigateByUrl(url);
      await fixture.whenStable();

      expect(current()).toEqual([]);
      expect(activeLinks()).toEqual([]);
    },
  );

  it('nav_OnTheList_QuotesIsMarkedCurrentAndActive', () => {
    expect(current().map((a) => a.textContent!.trim())).toEqual(['Quotes']);
    expect(current()[0].getAttribute('aria-current')).toBe('page');
    expect(activeLinks().length).toBe(1);
  });

  it.each(['/quotes?size=5', '/quotes?page=2&size=5', '/quotes#top'])(
    'nav_OnTheListWithQueryOrFragment_%s_QuotesStaysCurrent',
    async (url) => {
      await router.navigateByUrl(url);
      await fixture.whenStable();

      expect(current().map((a) => a.textContent!.trim())).toEqual(['Quotes']);
    },
  );

  it('nav_ListThenDetailThenBack_CurrentMarkFollowsTheRoute', async () => {
    await router.navigateByUrl('/quotes/1');
    await fixture.whenStable();
    expect(current()).toEqual([]);

    await router.navigateByUrl('/quotes');
    await fixture.whenStable();
    expect(current().length).toBe(1);
  });

  it('navigation_AfterTheFirstPage_MovesFocusToMain', async () => {
    await router.navigateByUrl('/quotes/5');
    await fixture.whenStable();

    expect(document.activeElement).toBe(el().querySelector('main#main-content'));
  });

  it('navigation_InitialPageLoad_DoesNotStealFocus', () => {
    expect(document.activeElement).not.toBe(el().querySelector('main#main-content'));
  });

  it('skipLink_Activated_MovesFocusToMainWithoutChangingTheUrl', async () => {
    const before = router.url;

    el().querySelector<HTMLAnchorElement>('a.skip')!.click();
    await fixture.whenStable();

    expect(document.activeElement).toBe(el().querySelector('main#main-content'));
    expect(router.url).toBe(before);
  });

  it('shell_Renders_OneMainLandmarkAndOneNavigation', () => {
    expect(el().querySelectorAll('main').length).toBe(1);
    expect(el().querySelectorAll('nav[aria-label="Main"]').length).toBe(1);
    expect(el().querySelectorAll('header').length).toBe(1);
  });

  describe('refresh button', () => {
    const button = () => el().querySelector<HTMLButtonElement>('button[aria-label="Refresh quotes"]');

    it('refresh_OnTheListRoute_IsShownAfterSignIn', () => {
      const links = Array.from(el().querySelectorAll('nav[aria-label="Main"] > *'));
      expect(button()).not.toBeNull();
      expect(button()!.title).toBe('Refresh quotes');
      expect(links.indexOf(button()!)).toBe(links.length - 1);
      expect(links[links.length - 2].textContent).toContain('Sign in');
    });

    it('refresh_ListWithQueryString_StillShown', async () => {
      await router.navigateByUrl('/quotes?size=5');
      await fixture.whenStable();
      expect(button()).not.toBeNull();
    });

    it.each(['/quotes/1', '/login'])('refresh_On_%s_IsHidden', async (url) => {
      await router.navigateByUrl(url);
      await fixture.whenStable();
      expect(button()).toBeNull();
    });

    it('refresh_DoubleClickInTheSameTask_SendsOneRequest', async () => {
      const b = button()!;
      b.click();
      b.click(); // arrives before change detection has disabled the button
      await fixture.whenStable();

      const pending = http.match((r) => r.method === 'GET' && r.url === '/api/quotes');
      expect(pending.length).toBe(1);
      expect(pending[0].cancelled).toBe(false);
      pending[0].flush([]);
    });

    it('refresh_Clicked_SendsOneRequest_DisablesAndSpinsUntilItSettles', async () => {
      button()!.click();
      await fixture.whenStable();

      expect(button()!.disabled).toBe(true);
      expect(button()!.classList.contains('spinning')).toBe(true);
      button()!.click(); // ignored: a disabled button does not fire click
      const pending = http.match((r) => r.method === 'GET' && r.url === '/api/quotes');
      expect(pending.length).toBe(1);

      pending[0].flush([]);
      await fixture.whenStable();
      expect(button()!.disabled).toBe(false);
      expect(button()!.classList.contains('spinning')).toBe(false);
    });
  });
});
