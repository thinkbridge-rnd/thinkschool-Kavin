import { provideHttpClient, withInterceptors } from '@angular/common/http';
import {
  HttpTestingController,
  TestRequest,
  provideHttpClientTesting,
} from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { AuthService, LOGIN_URL } from '../auth/auth.service';
import { authInterceptor } from '../auth/auth.interceptor';
import { QuoteCreateSignal } from './quote-create-signal';

// Mocked HTTP (HttpTestingController) + jsdom. These prove what the Signal Forms client SENDS and
// how the UI REACTS. They do not prove the real API answers this way (real-backend evidence) or
// real keyboard / screen-reader behaviour (browser checks). User input is simulated with DOM
// `input` and `blur` events, which is what the [formField] directive listens to; the model is
// never written directly.
const AUTHOR = 'Kavin';
const TEXT = 'Small improvements lead to big results.';

describe('QuoteCreateSignal (Signal Forms preview, mocked HTTP, jsdom)', () => {
  let fixture: ComponentFixture<QuoteCreateSignal>;
  let component: QuoteCreateSignal;
  let http: HttpTestingController;
  let auth: AuthService;
  let created: number;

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
    fixture = TestBed.createComponent(QuoteCreateSignal);
    component = fixture.componentInstance;
    created = 0;
    component.created.subscribe(() => created++);
  });

  afterEach(() => {
    auth.logout();
    http.verify();
  });

  // ---------- helpers ----------
  const el = (): HTMLElement => fixture.nativeElement;
  const one = <T extends Element>(selector: string): T => {
    const found = el().querySelector<T>(selector);
    if (!found) {
      throw new Error(`No element for ${selector}`);
    }
    return found;
  };
  const maybe = (selector: string): Element | null => el().querySelector(selector);
  const author = (): HTMLInputElement => one<HTMLInputElement>('input[type="text"]');
  const text = (): HTMLTextAreaElement => one<HTMLTextAreaElement>('textarea');
  const trigger = (): HTMLButtonElement => one<HTMLButtonElement>('button[aria-expanded]');
  const submitButton = (): HTMLButtonElement => one<HTMLButtonElement>('form.form button[type="submit"]');
  const cancelButton = (): HTMLButtonElement =>
    Array.from(el().querySelectorAll<HTMLButtonElement>('form.form button')).find(
      (b) => b.textContent?.trim() === 'Cancel',
    )!;
  const status = (): string => one('output.status').textContent!.trim();
  const alerts = (): string[] =>
    Array.from(el().querySelectorAll('[role="alert"]')).map((n) => n.textContent!.replace(/\s+/g, ' ').trim());
  const errorText = (id: string): string => document.getElementById(id)?.textContent?.replace(/\s+/g, ' ').trim() ?? '';
  const form = () => component.quoteForm;

  // whenStable() does not wait for promise continuations: the submit action is async, so also let
  // one macrotask pass before checking the DOM again.
  async function settle(): Promise<void> {
    await fixture.whenStable();
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
    await fixture.whenStable();
  }
  async function type(target: HTMLInputElement | HTMLTextAreaElement, value: string): Promise<void> {
    target.value = value;
    target.dispatchEvent(new Event('input'));
    await settle();
  }
  async function blur(target: HTMLElement): Promise<void> {
    target.dispatchEvent(new Event('blur'));
    await settle();
  }
  async function open(): Promise<void> {
    await settle();
    trigger().click();
    await settle();
  }
  async function clickSubmit(): Promise<void> {
    submitButton().click();
    await settle();
  }
  async function fill(a: string, t: string): Promise<void> {
    await type(author(), a);
    await type(text(), t);
  }
  async function signIn(): Promise<void> {
    auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
    http.expectOne(LOGIN_URL).flush({ access_token: 'fake-access-token-for-tests', refresh_token: 'x', expires_in: 900 });
    await settle();
  }
  const postRequest = (): TestRequest => http.expectOne((r) => r.method === 'POST' && r.url === '/api/quotes');
  const noPost = (): void => http.expectNone((r) => r.method === 'POST');
  const created201 = { status: 201, statusText: 'Created' };

  function danglingReferences(): string[] {
    const missing: string[] = [];
    for (const attr of ['aria-describedby', 'aria-labelledby', 'aria-controls']) {
      for (const node of Array.from(el().querySelectorAll(`[${attr}]`))) {
        for (const id of node.getAttribute(attr)!.split(/\s+/).filter(Boolean)) {
          if (!document.getElementById(id)) {
            missing.push(`${attr}->${id}`);
          }
        }
      }
    }
    return missing;
  }
  const describedBy = (node: Element): string[] =>
    (node.getAttribute('aria-describedby') ?? '').split(/\s+/).filter(Boolean);

  // ================= initial / pristine / touched =================
  describe('state transitions', () => {
    it('initial_BeforeOpening_IsCollapsedWithNoForm', async () => {
      await settle();
      expect(trigger().getAttribute('aria-expanded')).toBe('false');
      expect(maybe('form')).toBeNull();
      expect(danglingReferences()).toEqual([]);
    });

    it('initial_AfterOpening_IsPristineUntouchedAndShowsNoErrors', async () => {
      await open();

      expect(form().author().dirty()).toBe(false);
      expect(form().author().touched()).toBe(false);
      expect(form().text().dirty()).toBe(false);
      expect(form().text().touched()).toBe(false);
      expect(maybe('.error')).toBeNull();
      expect(author().getAttribute('aria-invalid')).toBe('false');
      expect(document.activeElement).toBe(author());
    });

    it('focus_WithoutEditing_DoesNotMakeTheFieldDirtyOrTouched', async () => {
      await open();
      author().focus(); // already focused by opening; focusing alone is not an edit
      await settle();

      expect(document.activeElement).toBe(author());
      expect(form().author().dirty()).toBe(false);
      expect(form().author().touched()).toBe(false);
      expect(maybe('.error')).toBeNull();
    });

    it('typing_ActualUserInput_MakesTheFieldDirtyButNotTouched', async () => {
      await open();

      await type(author(), 'K');

      expect(form().author().dirty()).toBe(true);
      expect(form().author().touched()).toBe(false);
      expect(form().text().dirty()).toBe(false);
      expect(maybe('.error')).toBeNull();
    });

    it('blur_OnEmptyField_MakesItTouchedAndShowsRequiredError', async () => {
      await open();

      await blur(author());

      expect(form().author().touched()).toBe(true);
      expect(form().author().dirty()).toBe(false);
      expect(errorText(`${component.ids.authorError}`)).toContain("Enter the author name. It can't be empty or only spaces.");
      expect(author().getAttribute('aria-invalid')).toBe('true');
      expect(maybe(`#${component.ids.textError}`)).toBeNull(); // other field is untouched
    });

    it('typing_AfterBlurError_ClearsTheErrorImmediately', async () => {
      await open();
      await blur(author());

      await type(author(), 'K');

      expect(maybe(`#${component.ids.authorError}`)).toBeNull();
      expect(author().getAttribute('aria-invalid')).toBe('false');
    });
  });

  describe('reset semantics (documents the Signal Forms preview behaviour)', () => {
    it('reset_WithValue_ClearsValueDirtyAndTouched', async () => {
      await open();
      await type(author(), AUTHOR);
      await blur(author());
      expect(form().author().dirty()).toBe(true);
      expect(form().author().touched()).toBe(true);

      form()().reset({ author: '', text: '' });
      await settle();

      expect(form().author().value()).toBe('');
      expect(form().author().dirty()).toBe(false);
      expect(form().author().touched()).toBe(false);
    });

    it('setValueDirectly_ClearingTheModel_KeepsTouchedAndDirty', async () => {
      await open();
      await type(author(), AUTHOR);
      await blur(author());

      form().author().value.set('');
      await settle();

      expect(form().author().value()).toBe('');
      expect(form().author().touched()).toBe(true); // why submit/cancel call reset(), not only set()
      expect(form().author().dirty()).toBe(true);
    });
  });

  // ================= validation =================
  describe('validation (trim-aware, mirrors Quote.Create)', () => {
    const whitespace: [string, string][] = [
      ['spaces', '   '],
      ['tab and newline', '\t\n\r'],
      ['U+0085 next line (.NET trims it, JS trim does not)', '\u0085'],
      ['U+00A0 no-break space', '  '],
      ['U+3000 ideographic space', '　'],
      ['U+2028 line separator', ' '],
    ];
    for (const [name, value] of whitespace) {
      it(`whitespaceOnly_${name.split(' ')[0]}_IsRejectedAsRequired`, async () => {
        await open();
        await fill(value, value);
        await clickSubmit();

        expect(errorText(component.ids.authorError)).toContain("can't be empty");
        expect(errorText(component.ids.textError)).toContain("can't be empty");
        noPost();
      });
    }

    it('feff_ZeroWidthNoBreakSpace_IsNotWhitespaceForDotNetSoItCountsAsContent', async () => {
      await open();
      await signIn();
      await fill('﻿', TEXT);
      await clickSubmit();

      expect(maybe(`#${component.ids.authorError}`)).toBeNull();
      expect(postRequest().request.body).toEqual({ author: '﻿', text: TEXT });
    });

    const boundaries: [string, 'author' | 'text', number, boolean][] = [
      ['author', 'author', 1, true],
      ['author', 'author', 200, true],
      ['author', 'author', 201, false],
      ['text', 'text', 1, true],
      ['text', 'text', 1000, true],
      ['text', 'text', 1001, false],
    ];
    for (const [label, field, length, valid] of boundaries) {
      it(`${label}Length_${length}_Is${valid ? 'Accepted' : 'Rejected'}`, async () => {
        await open();
        const a = field === 'author' ? 'a'.repeat(length) : AUTHOR;
        const t = field === 'text' ? 't'.repeat(length) : TEXT;
        await fill(a, t);
        await blur(author());
        await blur(text());

        expect(form()[field]().invalid()).toBe(!valid);
        const id = field === 'author' ? component.ids.authorError : component.ids.textError;
        if (valid) {
          expect(maybe(`#${id}`)).toBeNull();
        } else {
          expect(errorText(id)).toContain(`It is ${length} now.`);
        }
      });
    }

    it('paddedValue_ValidAfterTrimming_IsAcceptedAndSentTrimmed', async () => {
      await open();
      await signIn();
      await fill(`  ${'a'.repeat(200)}  `, `\n${'t'.repeat(1000)} `);
      await clickSubmit();

      expect(form().author().invalid()).toBe(false);
      expect(postRequest().request.body).toEqual({ author: 'a'.repeat(200), text: 't'.repeat(1000) });
    });

    it('emoji_CountsAsTwoUtf16CodeUnitsLikeDotNet', async () => {
      await open();
      await fill('😀'.repeat(100), '😀'.repeat(500)); // 200 and 1000 units
      await blur(author());
      await blur(text());
      expect(form().author().invalid()).toBe(false);
      expect(form().text().invalid()).toBe(false);

      await type(author(), '😀'.repeat(100) + 'a'); // 201 units
      expect(errorText(component.ids.authorError)).toContain('It is 201 now.');
    });

    it('counters_ShowTrimmedLength', async () => {
      await open();
      await type(author(), '  Kav  ');

      expect(document.getElementById(component.ids.authorCount)!.textContent!.trim()).toBe('3 of 200 characters');
    });
  });

  // ================= submit =================
  describe('submitting', () => {
    it('submit_EmptyForm_ShowsBothErrorsFocusesFirstInvalidAndSendsNothing', async () => {
      await open();
      await signIn();

      await clickSubmit();

      expect(errorText(component.ids.authorError)).toContain('Enter the author name');
      expect(errorText(component.ids.textError)).toContain('Enter the quote text');
      expect(form().author().touched()).toBe(true);
      expect(form().text().touched()).toBe(true);
      expect(document.activeElement).toBe(author());
      noPost();
    });

    it('submit_OnlyTextInvalid_FocusesTheTextField', async () => {
      await open();
      await signIn();
      await type(author(), AUTHOR);

      await clickSubmit();

      expect(document.activeElement).toBe(text());
    });

    it('submit_Valid_SendsExactlyAuthorAndTextWithBearerToken', async () => {
      await open();
      await signIn();
      await fill('  Kavin ', `${TEXT}\n`);

      await clickSubmit();

      const req = postRequest();
      expect(req.request.body).toEqual({ author: 'Kavin', text: TEXT });
      expect(Object.keys(req.request.body as object).sort()).toEqual(['author', 'text']);
      expect(req.request.headers.get('Authorization')).toBe('Bearer fake-access-token-for-tests');
      req.flush({ id: 7, author: 'Kavin', text: TEXT }, created201);
      await settle();
    });

    it('submit_InFlight_MakesFieldsReadOnlyShowsProgressAndIgnoresASecondSubmit', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);

      await clickSubmit();
      await clickSubmit(); // second attempt while the first is open

      expect(status()).toBe('Creating quote…');
      expect(submitButton().textContent!.trim()).toBe('Creating…');
      expect(author().readOnly).toBe(true);
      expect(text().readOnly).toBe(true);
      expect(one('form.form').getAttribute('aria-busy')).toBe('true');
      const req = postRequest(); // exactly one request
      req.flush({ id: 1, author: AUTHOR, text: TEXT }, created201);
      await settle();
    });

    it('submit_Success_ResetsEverythingEmitsCreatedAndReturnsFocusToTheOpener', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();

      postRequest().flush({ id: 9, author: AUTHOR, text: TEXT }, created201);
      await settle();

      expect(created).toBe(1);
      expect(status()).toBe('Quote created.');
      expect(maybe('form')).toBeNull();
      expect(form().author().value()).toBe('');
      expect(form().author().dirty()).toBe(false);
      expect(form().author().touched()).toBe(false);
      expect(form().text().touched()).toBe(false);
      expect(document.activeElement).toBe(trigger());

      trigger().click(); // reopen: clean, no errors, nothing left over
      await settle();
      expect(author().value).toBe('');
      expect(maybe('.error')).toBeNull();
      expect(author().getAttribute('aria-invalid')).toBe('false');
    });

    it('submit_NotSignedIn_AsksToSignInKeepsTheDraftAndSendsNothing', async () => {
      await open();
      await fill(AUTHOR, TEXT);

      await clickSubmit();

      expect(alerts().join(' ')).toContain('Sign in first');
      expect(author().value).toBe(AUTHOR);
      noPost();
    });
  });

  // ================= failures =================
  describe('failed requests', () => {
    async function submitValid(): Promise<void> {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();
    }

    it('failure_400WithFieldErrors_ShowsThemOnTheFieldsFocusesFirstAndKeepsTheDraft', async () => {
      await submitValid();

      postRequest().flush(
        { errors: { author: ['Author is too short for the server.'], text: ['Text rejected.'] } },
        { status: 400, statusText: 'Bad Request' },
      );
      await settle();

      expect(errorText(component.ids.authorError)).toContain('Author is too short for the server.');
      expect(errorText(component.ids.textError)).toContain('Text rejected.');
      expect(author().getAttribute('aria-invalid')).toBe('true');
      expect(describedBy(author())).toContain(component.ids.authorError);
      expect(document.activeElement).toBe(author());
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
      expect(created).toBe(0);
      expect(danglingReferences()).toEqual([]);
    });

    it('failure_400_ResubmittingTheRejectedValuesSendsNothing', async () => {
      await submitValid();
      postRequest().flush({ errors: { author: ['Nope.'] } }, { status: 400, statusText: 'Bad Request' });
      await settle();

      await clickSubmit();

      noPost();
      expect(errorText(component.ids.authorError)).toContain('Nope.');
    });

    it('failure_400_EditingTheFieldClearsItsServerErrorAndAllowsRetry', async () => {
      await submitValid();
      postRequest().flush(
        { errors: { author: ['Nope.'], text: ['Also nope.'] } },
        { status: 400, statusText: 'Bad Request' },
      );
      await settle();

      await type(author(), 'Kavin V');

      expect(maybe(`#${component.ids.authorError}`)).toBeNull();
      expect(errorText(component.ids.textError)).toContain('Also nope.'); // other field's error stays
      await type(text(), `${TEXT} Edited.`);
      await clickSubmit();
      postRequest().flush({ id: 2, author: 'Kavin V', text: `${TEXT} Edited.` }, created201);
      await settle();
      expect(created).toBe(1);
    });

    it('failure_401_ExpiresTheSessionKeepsTheDraftAndFocusesSignIn', async () => {
      await submitValid();

      postRequest().flush({}, { status: 401, statusText: 'Unauthorized' });
      await settle();

      expect(auth.signedIn()).toBe(false);
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
      expect(alerts().join(' ')).toContain('session has expired');
    });

    it('failure_403_ShowsAPermissionMessageAndKeepsTheDraft', async () => {
      await submitValid();

      postRequest().flush({}, { status: 403, statusText: 'Forbidden' });
      await settle();

      expect(alerts().join(' ')).toContain("Couldn't create the quote.");
      expect(author().value).toBe(AUTHOR);
      expect(submitButton().textContent!.trim()).toBe('Submit quote');
    });

    for (const status of [500, 503]) {
      it(`failure_${status}_KeepsTheDraftAndAllowsAnIntentionalRetry`, async () => {
        await submitValid();
        postRequest().flush({}, { status, statusText: 'Server Error' });
        await settle();

        expect(alerts().join(' ')).toContain("Couldn't create the quote.");
        expect(author().value).toBe(AUTHOR);
        noPost(); // never retried automatically

        await clickSubmit();
        postRequest().flush({ id: 3, author: AUTHOR, text: TEXT }, created201);
        await settle();
        expect(created).toBe(1);
      });
    }

    it('failure_NetworkError_KeepsTheDraftAndReportsAnUnknownOutcome', async () => {
      await submitValid();

      postRequest().error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
      await settle();

      expect(alerts().join(' ')).toContain("Couldn't create the quote.");
      expect(author().value).toBe(AUTHOR);
      expect(created).toBe(0);
    });

    it('failure_Any_ClearsTheCreatingStatusAndReenablesTheFields', async () => {
      await submitValid();
      postRequest().flush({}, { status: 503, statusText: 'Service Unavailable' });
      await settle();

      expect(status()).toBe('');
      expect(author().readOnly).toBe(false);
    });
  });

  // ================= cancel / accessibility =================
  describe('cancel and accessibility', () => {
    it('cancel_AfterTyping_DiscardsTheDraftResetsStateAndReopensClean', async () => {
      await open();
      await fill(AUTHOR, TEXT);
      await blur(author());

      cancelButton().click();
      await settle();
      expect(maybe('form')).toBeNull();
      expect(document.activeElement).toBe(trigger());

      trigger().click();
      await settle();
      expect(author().value).toBe('');
      expect(text().value).toBe('');
      expect(form().author().dirty()).toBe(false);
      expect(form().author().touched()).toBe(false);
      expect(maybe('.error')).toBeNull();
    });

    it('collapse_ToggleClosed_KeepsTheDraft', async () => {
      await open();
      await fill(AUTHOR, TEXT);

      trigger().click();
      await settle();
      expect(component.hasDraft()).toBe(true);

      trigger().click();
      await settle();
      expect(author().value).toBe(AUTHOR);
    });

    it('labels_EachFieldHasAnAssociatedLabelAndRequiredMarker', async () => {
      await open();

      expect(one<HTMLLabelElement>(`label[for="${component.ids.author}"]`).textContent).toContain('Author');
      expect(one<HTMLLabelElement>(`label[for="${component.ids.text}"]`).textContent).toContain('Quote text');
      expect(author().getAttribute('aria-required')).toBe('true');
      expect(text().getAttribute('aria-required')).toBe('true');
    });

    it('aria_DescribedByListsErrorFirstThenHintAndCountAndEveryIdExists', async () => {
      await open();
      expect(describedBy(author())).toEqual([component.ids.authorHint, component.ids.authorCount]);

      await blur(author());

      expect(describedBy(author())).toEqual([
        component.ids.authorError,
        component.ids.authorHint,
        component.ids.authorCount,
      ]);
      expect(danglingReferences()).toEqual([]);
    });

    it('errors_AreNotAnnouncedAsAlertsPerKeystroke', async () => {
      await open();
      await blur(author());

      expect(alerts()).toEqual([]); // field errors are tied to the field, not a live alert
    });
  });
});
