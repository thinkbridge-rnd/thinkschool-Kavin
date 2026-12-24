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
import { provideRouter } from '@angular/router';
import { QuoteCreate } from './quote-create';
import { QuotesExplorer } from './quotes-explorer';
import { Quote } from './quote.model';

// All HTTP is mocked (HttpTestingController) and the DOM is jsdom. These tests prove what the client
// SENDS and how the UI REACTS. They do not prove the real API answers this way (see the real-backend
// evidence) and they cannot prove real keyboard or screen-reader behaviour (see the browser checks).
const FAKE_TOKEN = 'fake-access-token-for-tests';
const AUTHOR = 'Kavin';
const TEXT = 'Small improvements lead to big results.';

describe('QuoteCreate (mocked HTTP, jsdom)', () => {
  let fixture: ComponentFixture<QuoteCreate>;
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
    fixture = TestBed.createComponent(QuoteCreate);
    created = 0;
    fixture.componentInstance.created.subscribe(() => created++);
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
  const author = (): HTMLInputElement => one<HTMLInputElement>('input[formcontrolname="author"]');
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
  const active = (): Element | null => document.activeElement;

  async function settle(): Promise<void> {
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
    await settle(); // first render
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
    http.expectOne(LOGIN_URL).flush({ access_token: FAKE_TOKEN, refresh_token: 'x', expires_in: 900 });
    await settle();
  }
  const postRequest = (): TestRequest => http.expectOne((r) => r.method === 'POST' && r.url === '/api/quotes');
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
  const describedText = (node: Element): string =>
    describedBy(node).map((id) => document.getElementById(id)!.textContent!.trim()).join(' | ');

  describe('accessible names', () => {
    it('buttons_OpenerAndSubmit_HaveDifferentNames', async () => {
      await open();

      expect(trigger().textContent!.trim()).toBe('Create Quote');
      expect(submitButton().textContent!.trim()).toBe('Submit quote');
    });
  });

  // ================= A. Initial =================
  describe('initial state', () => {
    it('initial_BeforeOpening_ShowsOnlyACollapsedCreateQuoteButton', async () => {
      await settle();
      expect(trigger().textContent).toContain('Create Quote');
      expect(trigger().getAttribute('aria-expanded')).toBe('false');
      expect(maybe('form')).toBeNull();
      expect(trigger().hasAttribute('aria-controls')).toBe(false); // no reference to a panel that is not rendered
      expect(danglingReferences()).toEqual([]);
    });

    it('initial_AfterOpening_ShowsEmptyFormWithNoErrors', async () => {
      await open();

      expect(trigger().getAttribute('aria-expanded')).toBe('true');
      expect(one('h2').textContent).toBe('Create Quote');
      expect(author().value).toBe('');
      expect(text().value).toBe('');
      expect(maybe('.error')).toBeNull();
      expect(alerts()).toEqual([]);
      expect(author().getAttribute('aria-invalid')).toBe('false');
      expect(text().getAttribute('aria-invalid')).toBe('false');
      expect(status()).toBe('');
    });

    it('initial_AfterOpening_MovesFocusToTheAuthorField', async () => {
      await open();
      expect(active()).toBe(author());
    });

    it('initial_Counters_ShowZeroOfTheBackendLimits', async () => {
      await open();
      const counts = Array.from(el().querySelectorAll('.count')).map((n) => n.textContent!.trim());
      expect(counts).toEqual(['0 of 200 characters', '0 of 1000 characters']);
    });

    it('initial_NoNativeMaxlengthAttributes_SoPaddedValidInputCanBeEntered', async () => {
      await open();
      expect(author().hasAttribute('maxlength')).toBe(false);
      expect(text().hasAttribute('maxlength')).toBe(false);
    });
  });

  // ================= Accessibility markup =================
  describe('accessibility markup', () => {
    beforeEach(open);

    it('labels_EachFieldHasAVisibleLabelPointingAtItsUniqueId', () => {
      for (const [control, name] of [
        [author(), 'Author'],
        [text(), 'Quote text'],
      ] as const) {
        const label = one<HTMLLabelElement>(`label[for="${control.id}"]`);
        expect(label.textContent).toContain(name);
        expect(control.id).not.toBe('');
      }
      expect(author().id).not.toBe(text().id);
      const ids = Array.from(el().querySelectorAll('[id]')).map((n) => n.id);
      expect(new Set(ids).size).toBe(ids.length);
    });

    it('requiredSemantics_BothFieldsAreAriaRequired', () => {
      expect(author().getAttribute('aria-required')).toBe('true');
      expect(text().getAttribute('aria-required')).toBe('true');
    });

    it('placeholders_AreNotUsedInsteadOfLabels', () => {
      expect(author().hasAttribute('placeholder')).toBe(false);
      expect(text().hasAttribute('placeholder')).toBe(false);
    });

    it('describedby_Initially_PointsAtHintAndCounterOnly_AndEveryTargetExists', () => {
      for (const control of [author(), text()]) {
        const ids = describedBy(control);
        expect(ids).toHaveLength(2);
        expect(ids.every((id) => document.getElementById(id) !== null)).toBe(true);
        expect(ids.some((id) => id.endsWith('-error'))).toBe(false);
      }
      expect(danglingReferences()).toEqual([]);
    });

    it('form_IsNamedByItsHeading_AndHasNativeNovalidate', () => {
      const form = one<HTMLFormElement>('form.form');
      expect(form.noValidate).toBe(true);
      expect(document.getElementById(form.getAttribute('aria-labelledby')!)!.textContent).toBe('Create Quote');
    });

    it('statusRegion_IsAlwaysPresentAsOutputElement_AndAlertsAreNotPresentWhenIdle', () => {
      expect(one('output.status')).toBeTruthy();
      expect(alerts()).toEqual([]);
    });

    it('tabOrder_FollowsVisualOrder_AndUsesNoPositiveTabindex', () => {
      const focusable = Array.from(
        el().querySelectorAll<HTMLElement>('input, textarea, button, a[href], [tabindex]'),
      );
      expect(focusable.every((n) => !n.hasAttribute('tabindex') || Number(n.getAttribute('tabindex')) <= 0)).toBe(true);
      const names = focusable.map((n) => n.tagName.toLowerCase() + ':' + (n.id || n.textContent!.trim()));
      const form = names.slice(names.findIndex((n) => n.startsWith('input:quote-create')));
      expect(form.map((n) => n.split(':')[0])).toEqual(['input', 'textarea', 'button', 'button']);
    });
  });

  // ================= B. Invalid =================
  describe('invalid submission', () => {
    beforeEach(open);

    it('submit_EmptyForm_SendsNoRequestAndShowsBothErrors', async () => {
      await clickSubmit();

      http.expectNone('/api/quotes');
      const errors = Array.from(el().querySelectorAll('.error-line')).map((n) => n.textContent!.trim());
      expect(errors).toEqual([
        "Enter the author name. It can't be empty or only spaces.",
        "Enter the quote text. It can't be empty or only spaces.",
      ]);
    });

    it('submit_EmptyForm_MarksFieldsInvalidAndLinksErrorsFirstInDescribedby', async () => {
      await clickSubmit();

      for (const control of [author(), text()]) {
        expect(control.getAttribute('aria-invalid')).toBe('true');
        const ids = describedBy(control);
        expect(ids).toHaveLength(3);
        expect(ids[0]).toMatch(/-error$/);
        expect(document.getElementById(ids[0])!.textContent).toContain("can't be empty");
      }
      expect(danglingReferences()).toEqual([]);
    });

    it('submit_EmptyForm_FocusesTheFirstInvalidFieldWithItsErrorAlreadyDescribed', async () => {
      await clickSubmit();

      expect(active()).toBe(author());
      expect(describedText(author())).toContain('Enter the author name');
    });

    it('submit_AuthorValidTextEmpty_FocusesTheTextField', async () => {
      await type(author(), AUTHOR);
      await clickSubmit();

      expect(active()).toBe(text());
      expect(author().getAttribute('aria-invalid')).toBe('false');
      expect(text().getAttribute('aria-invalid')).toBe('true');
    });

    it('submit_RepeatedInvalidSubmits_KeepRefocusingTheFirstInvalidField', async () => {
      await clickSubmit();
      text().focus();
      await clickSubmit();

      expect(active()).toBe(author());
    });

    it('submit_WhitespaceOnlyAuthor_IsRejectedLikeTheApi', async () => {
      await fill('   \t  ', TEXT);
      await clickSubmit();

      http.expectNone('/api/quotes');
      expect(author().getAttribute('aria-invalid')).toBe('true');
      expect(text().getAttribute('aria-invalid')).toBe('false');
    });

    it('submit_WhitespaceOnlyText_IsRejectedLikeTheApi', async () => {
      await fill(AUTHOR, ' \n  \n ');
      await clickSubmit();

      http.expectNone('/api/quotes');
      expect(text().getAttribute('aria-invalid')).toBe('true');
      expect(active()).toBe(text());
    });

    it('errors_NotShownWhileTheFormIsUntouched_EvenWhenTyping', async () => {
      await type(author(), '');
      expect(maybe('.error')).toBeNull();
    });

    it('errors_ShownForAFieldAfterItIsTouchedAndLeft', async () => {
      await blur(author());

      expect(el().querySelectorAll('.error')).toHaveLength(1);
      expect(author().getAttribute('aria-invalid')).toBe('true');
      expect(text().getAttribute('aria-invalid')).toBe('false');
    });

    it('ariaInvalid_Transitions_FalseToTrueToFalseAsTheUserCorrectsTheField', async () => {
      expect(author().getAttribute('aria-invalid')).toBe('false');
      await clickSubmit();
      expect(author().getAttribute('aria-invalid')).toBe('true');
      await type(author(), AUTHOR);
      expect(author().getAttribute('aria-invalid')).toBe('false');
      expect(describedBy(author()).some((id) => id.endsWith('-error'))).toBe(false);
      expect(danglingReferences()).toEqual([]);
    });

    it('errorText_ExplainsTheProblemAndHowToFixIt', async () => {
      await fill('a'.repeat(201), 't'.repeat(1001));
      await clickSubmit();

      const messages = Array.from(el().querySelectorAll('.error-line')).map((n) => n.textContent!.trim());
      expect(messages).toEqual([
        'Shorten the author name to 200 characters or fewer. It is 201 now.',
        'Shorten the quote text to 1000 characters or fewer. It is 1001 now.',
      ]);
    });
  });

  // ================= Boundaries through the UI =================
  describe('length boundaries through the form', () => {
    beforeEach(open);

    async function submitAndGetBody(a: string, t: string): Promise<{ author: string; text: string }> {
      await signIn();
      await fill(a, t);
      await clickSubmit();
      const req = postRequest();
      const body = req.request.body as { author: string; text: string };
      req.flush({ id: 1, author: body.author, text: body.text }, created201);
      await settle();
      return body;
    }

    it('boundaries_AuthorOneCharacterAndTextOneCharacter_AreSent', async () => {
      expect(await submitAndGetBody('a', 't')).toEqual({ author: 'a', text: 't' });
    });

    it('boundaries_Author200AndText1000_AreSent', async () => {
      const body = await submitAndGetBody('a'.repeat(200), 't'.repeat(1000));
      expect(body.author).toHaveLength(200);
      expect(body.text).toHaveLength(1000);
    });

    it('boundaries_PaddedValuesWhoseTrimmedLengthIsAtTheLimit_AreAcceptedAndSentTrimmed', async () => {
      const body = await submitAndGetBody(`   ${'a'.repeat(200)}   `, `\n ${'t'.repeat(1000)} \n`);
      expect(body.author).toBe('a'.repeat(200));
      expect(body.text).toBe('t'.repeat(1000));
    });

    it('boundaries_Author201_IsRejectedAndNothingIsSent', async () => {
      await signIn();
      await fill('a'.repeat(201), TEXT);
      await clickSubmit();

      http.expectNone('/api/quotes');
      expect(author().getAttribute('aria-invalid')).toBe('true');
      expect(active()).toBe(author());
    });

    it('boundaries_Text1001_IsRejectedAndNothingIsSent', async () => {
      await signIn();
      await fill(AUTHOR, 't'.repeat(1001));
      await clickSubmit();

      http.expectNone('/api/quotes');
      expect(text().getAttribute('aria-invalid')).toBe('true');
      expect(active()).toBe(text());
    });

    it('boundaries_100EmojiAs200Utf16Units_IsAcceptedAnd101IsRejected', async () => {
      await signIn();
      await fill('😀'.repeat(101), TEXT);
      await clickSubmit();
      http.expectNone('/api/quotes');
      expect(author().getAttribute('aria-invalid')).toBe('true');

      await type(author(), '😀'.repeat(100));
      await clickSubmit();
      const req = postRequest();
      expect((req.request.body as { author: string }).author).toHaveLength(200);
      req.flush({ id: 1, author: 'x', text: 'y' }, created201);
    });

    it('counters_ReflectTrimmedLength_AndSayHowManyAreTooMany', async () => {
      await type(author(), `   ${'a'.repeat(5)}   `);
      await type(text(), 't'.repeat(1003));

      const counts = Array.from(el().querySelectorAll('.count')).map((n) => n.textContent!.trim());
      expect(counts).toEqual(['5 of 200 characters', '1003 of 1000 characters, 3 too many']);
    });
  });

  // ================= C. Valid / HTTP contract =================
  describe('valid submission', () => {
    beforeEach(async () => {
      await open();
      await signIn();
    });

    it('submit_Valid_PostsToApiQuotesWithExactlyAuthorAndTextTrimmed', async () => {
      await fill(`  ${AUTHOR}  `, `\n${TEXT}\t `);
      await clickSubmit();

      const req = postRequest();
      expect(req.request.url).toBe('/api/quotes');
      expect(req.request.method).toBe('POST');
      expect(req.request.body).toEqual({ author: AUTHOR, text: TEXT });
      expect(Object.keys(req.request.body as object).sort()).toEqual(['author', 'text']);
      req.flush({ id: 13, author: AUTHOR, text: TEXT }, created201);
    });

    it('submit_Valid_SendsTheBearerTokenToTheApi', async () => {
      await fill(AUTHOR, TEXT);
      await clickSubmit();

      const req = postRequest();
      expect(req.request.headers.get('Authorization')).toBe(`Bearer ${FAKE_TOKEN}`);
      req.flush({ id: 1, author: AUTHOR, text: TEXT }, created201);
    });

    it('submit_ExtraBodyOwnedFieldsAreNeverSent_NoIdOwnerOrTimestamp', async () => {
      await fill(AUTHOR, TEXT);
      await clickSubmit();

      const req = postRequest();
      const body = req.request.body as Record<string, unknown>;
      for (const forbidden of ['id', 'ownerId', 'createdAt', 'category', 'tags', 'isDeleted']) {
        expect(body).not.toHaveProperty(forbidden);
      }
      req.flush({ id: 1, author: AUTHOR, text: TEXT }, created201);
    });
  });

  // ================= D. Submitting =================
  describe('submitting state', () => {
    beforeEach(async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
    });

    it('submitting_WhileRequestIsOpen_ShowsProgressAndLocksTheDraft', async () => {
      await clickSubmit();

      expect(status()).toBe('Creating quote…');
      expect(submitButton().textContent!.trim()).toBe('Creating…');
      expect(submitButton().getAttribute('aria-disabled')).toBe('true');
      expect(one('form.form').getAttribute('aria-busy')).toBe('true');
      expect(author().readOnly).toBe(true);
      expect(text().readOnly).toBe(true);
      expect(alerts()).toEqual([]);
      postRequest().flush({ id: 1, author: AUTHOR, text: TEXT }, created201);
    });

    it('submitting_RepeatedClicksAndFormSubmits_SendExactlyOneRequest', async () => {
      submitButton().click();
      submitButton().click();
      one<HTMLFormElement>('form.form').dispatchEvent(new Event('submit'));
      await settle();

      const req = postRequest(); // expectOne fails if there were two
      req.flush({ id: 1, author: AUTHOR, text: TEXT }, created201);
    });

    it('submitting_Cancel_IsIgnoredWhileTheRequestIsOpen', async () => {
      await clickSubmit();
      cancelButton().click();
      await settle();

      expect(maybe('form.form')).not.toBeNull();
      expect(author().value).toBe(AUTHOR);
      postRequest().flush({ id: 1, author: AUTHOR, text: TEXT }, created201);
    });
  });

  // ================= E. Success =================
  describe('success', () => {
    beforeEach(async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();
    });

    it('success_201_AnnouncesCreatedClosesTheFormAndEmitsOnce', async () => {
      postRequest().flush({ id: 13, author: AUTHOR, text: TEXT }, { ...created201, headers: { Location: '/api/quotes/13' } });
      await settle();

      expect(status()).toBe('Quote created.');
      expect(maybe('form')).toBeNull();
      expect(trigger().getAttribute('aria-expanded')).toBe('false');
      expect(created).toBe(1);
      expect(alerts()).toEqual([]);
    });

    it('success_201_ReturnsFocusToTheCreateQuoteTrigger', async () => {
      postRequest().flush({ id: 13, author: AUTHOR, text: TEXT }, created201);
      await settle();
      expect(active()).toBe(trigger());
    });

    it('success_201_ResetsTheDraftSoReopeningShowsAnEmptyUntouchedForm', async () => {
      postRequest().flush({ id: 13, author: AUTHOR, text: TEXT }, created201);
      await settle();
      await open();

      expect(author().value).toBe('');
      expect(text().value).toBe('');
      expect(maybe('.error')).toBeNull();
      expect(author().getAttribute('aria-invalid')).toBe('false');
    });

    it('success_201WithAnUnexpectedBody_IsStillTreatedAsCreatedWithoutCrashing', async () => {
      postRequest().flush('<html>not json</html>', created201);
      await settle();

      expect(status()).toBe('Quote created.');
      expect(created).toBe(1);
    });
  });

  // ================= F. Backend validation =================
  describe('backend validation failure (400)', () => {
    beforeEach(async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();
    });

    const bad = { status: 400, statusText: 'Bad Request' };

    it('400_BothFields_ShowsEachMessageUnderItsFieldAndKeepsTheValues', async () => {
      postRequest().flush(
        { errors: { author: ['Author is required.'], text: ['Text must be 1000 characters or fewer.'] } },
        bad,
      );
      await settle();

      expect(describedText(author())).toContain('Author is required.');
      expect(describedText(text())).toContain('Text must be 1000 characters or fewer.');
      expect(author().getAttribute('aria-invalid')).toBe('true');
      expect(text().getAttribute('aria-invalid')).toBe('true');
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
      expect(status()).toBe('');
      expect(maybe('form')).not.toBeNull();
      expect(danglingReferences()).toEqual([]);
    });

    it('400_BothFields_FocusesTheFirstAffectedFieldWithItsErrorDescribed', async () => {
      postRequest().flush({ errors: { author: ['Author is required.'], text: ['Text is required.'] } }, bad);
      await settle();

      expect(active()).toBe(author());
      expect(describedText(author())).toContain('Author is required.');
    });

    it('400_OnlyText_FocusesTheTextField', async () => {
      postRequest().flush({ errors: { text: ['Text is required.'] } }, bad);
      await settle();

      expect(active()).toBe(text());
      expect(author().getAttribute('aria-invalid')).toBe('false');
    });

    it('400_MultipleMessagesForOneField_AreAllShown', async () => {
      postRequest().flush({ errors: { author: ['First problem.', 'Second problem.'] } }, bad);
      await settle();

      const lines = Array.from(one(`[id="${describedBy(author())[0]}"]`).querySelectorAll('.error-line')).map((n) =>
        n.textContent!.trim(),
      );
      expect(lines).toEqual(['First problem.', 'Second problem.']);
    });

    it('400_EditingAField_ClearsOnlyThatFieldsOutdatedServerError', async () => {
      postRequest().flush({ errors: { author: ['Author is required.'], text: ['Text is required.'] } }, bad);
      await settle();

      await type(author(), 'Someone else');

      expect(author().getAttribute('aria-invalid')).toBe('false');
      expect(describedText(author())).not.toContain('Author is required.');
      expect(text().getAttribute('aria-invalid')).toBe('true');
    });

    it('400_ResubmitWithoutChanges_SendsNoSecondPostAndFocusesTheRejectedField', async () => {
      postRequest().flush({ errors: { text: ['Text is not accepted.'] } }, bad);
      await settle();

      await clickSubmit();
      await clickSubmit();

      http.expectNone((r) => r.method === 'POST');
      expect(active()).toBe(text());
      expect(describedText(text())).toContain('Text is not accepted.');
    });

    it('400_EditOnlyTheOtherField_StillBlocksTheUnchangedRejectedField', async () => {
      postRequest().flush({ errors: { text: ['Text is not accepted.'] } }, bad);
      await settle();

      await type(author(), 'Another author');
      await clickSubmit();

      http.expectNone((r) => r.method === 'POST');
    });

    it('400_AfterCorrection_AllowsAnIntentionalResubmit', async () => {
      postRequest().flush({ errors: { author: ['Author is required.'] } }, bad);
      await settle();
      await type(author(), 'Fixed');
      await clickSubmit();

      const req = postRequest();
      expect(req.request.body).toEqual({ author: 'Fixed', text: TEXT });
      req.flush({ id: 2, author: 'Fixed', text: TEXT }, created201);
    });

    it('400_UnexpectedBody_ShowsAGenericAlertAndNeverTheBody', async () => {
      postRequest().flush('<script>alert(1)</script>', bad);
      await settle();

      expect(alerts()).toHaveLength(1);
      expect(alerts()[0]).toContain('The server did not accept the quote');
      expect(alerts()[0]).not.toContain('script');
      expect(author().value).toBe(AUTHOR);
    });

    it('400_UnknownFieldNames_AreIgnoredAndFallBackToAGenericAlert', async () => {
      postRequest().flush({ errors: { ownerId: ['Owner is wrong.'] } }, bad);
      await settle();

      expect(alerts()[0]).toContain('The server did not accept the quote');
      expect(maybe('.error')).toBeNull();
    });

    it('400_ServerMessage_IsRenderedAsTextNotHtml', async () => {
      postRequest().flush({ errors: { author: ['<b>bold</b>'] } }, bad);
      await settle();

      expect(one(`[id="${describedBy(author())[0]}"]`).textContent).toContain('<b>bold</b>');
      expect(maybe('b')).toBeNull();
    });
  });

  // ================= G. Authentication failure =================
  describe('authentication failure', () => {
    it('unauthenticatedSubmit_ValidDraft_SendsNoPostAndPromptsSignInKeepingTheDraft', async () => {
      await open();
      await fill(AUTHOR, TEXT);
      await clickSubmit();

      http.expectNone('/api/quotes');
      expect(alerts().join(' ')).toContain('Sign in first');
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
      expect(active()).toBe(one('input[type="email"]'));
    });

    it('invalidDraftWhileSignedOut_ReportsValidationFirst', async () => {
      await open();
      await clickSubmit();

      expect(active()).toBe(author());
      expect(alerts().join(' ')).not.toContain('Sign in first');
    });

    it('401_ExpiredSession_ShowsSessionExpiredKeepsDraftAndFocusesSignIn', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();

      postRequest().flush(null, { status: 401, statusText: 'Unauthorized' });
      await settle();

      expect(auth.signedIn()).toBe(false);
      expect(alerts().join(' ')).toContain('Your session has expired');
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
      expect(active()).toBe(one('input[type="email"]'));
      expect(submitButton().getAttribute('aria-disabled')).toBe('false');
      expect(status()).toBe('');
    });

    it('401_AfterSigningInAgain_NothingIsResubmittedAutomaticallyAndTheDraftIsIntact', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();
      postRequest().flush(null, { status: 401, statusText: 'Unauthorized' });
      await settle();

      await signIn();
      await new Promise((resolve) => setTimeout(resolve, 20)); // any hidden resubmit would have fired by now

      http.expectNone((r) => r.method === 'POST');
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
      expect(created).toBe(0);
    });

    it('401_AfterSigningInAgain_TheKeptDraftCanBeSubmittedWithTheNewToken', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();
      postRequest().flush(null, { status: 401, statusText: 'Unauthorized' });
      await settle();

      await signIn();
      await clickSubmit();

      const req = postRequest();
      expect(req.request.body).toEqual({ author: AUTHOR, text: TEXT });
      expect(req.request.headers.get('Authorization')).toBe(`Bearer ${FAKE_TOKEN}`);
      req.flush({ id: 3, author: AUTHOR, text: TEXT }, created201);
    });

    it('403_Forbidden_ShowsAPermissionMessageKeepsDraftAndSession', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();

      postRequest().flush(null, { status: 403, statusText: 'Forbidden' });
      await settle();

      expect(alerts().join(' ')).toContain("isn't allowed to create quotes");
      expect(alerts().join(' ')).not.toContain('session has expired');
      expect(auth.signedIn()).toBe(true);
      expect(author().value).toBe(AUTHOR);
      expect(maybe('app-sign-in-form')).toBeNull();
    });

    it('signOut_SignedIn_ShowsSignInKeepsDraftAndMovesFocusToEmail', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);

      one<HTMLButtonElement>('button.link').click();
      await settle();

      expect(auth.signedIn()).toBe(false);
      expect(status()).toBe('Signed out.');
      expect(maybe('app-sign-in-form')).not.toBeNull();
      expect(author().value).toBe(AUTHOR);
      expect(active()).toBe(one('input[type="email"]'));
    });

    it('signIn_FromTheCard_ShowsSignedInAndFocusesTheAuthorField', async () => {
      await open();
      const email = one<HTMLInputElement>('input[type="email"]');
      const password = one<HTMLInputElement>('input[type="password"]');
      await type(email, 'person@example.test');
      await type(password, 'not-a-real-password');
      one<HTMLFormElement>('app-sign-in-form form').dispatchEvent(new Event('submit'));
      await settle();

      const login = http.expectOne(LOGIN_URL);
      expect(login.request.body).toEqual({ email: 'person@example.test', password: 'not-a-real-password' });
      login.flush({ access_token: FAKE_TOKEN, refresh_token: 'x', expires_in: 900 });
      await settle();

      expect(auth.signedIn()).toBe(true);
      expect(status()).toBe('Signed in.');
      expect(maybe('app-sign-in-form')).toBeNull();
      expect(active()).toBe(author());
      expect(password.value).toBe('');
    });
  });

  // ================= H. Server and network failures =================
  describe('server and network failures', () => {
    beforeEach(async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();
    });

    it.each([
      [500, 'Internal Server Error', 'ran into a problem'],
      [503, 'Service Unavailable', 'temporarily unavailable'],
    ])('%i_ShowsAnAccessibleAlertKeepsValuesAndNeverRetriesByItself', async (code, statusText, fragment) => {
      postRequest().flush(
        { title: 'Internal Server Error', detail: 'SQLite Error 5: database is locked at C:\\data\\quotes.db' },
        { status: code, statusText },
      );
      await settle();
      await new Promise((resolve) => setTimeout(resolve, 20)); // any hidden retry would have fired by now
      await settle();

      expect(alerts()).toHaveLength(1);
      expect(alerts()[0]).toContain(fragment);
      expect(alerts()[0]).toContain('Check the list first');
      expect(alerts()[0]).not.toMatch(/sqlite|locked|quotes\.db/i);
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
      expect(author().readOnly).toBe(false);
      expect(status()).toBe('');
      http.expectNone('/api/quotes'); // no automatic retry
    });

    it('networkFailure_Status0_SaysTheApiCannotBeReachedAndKeepsValues', async () => {
      postRequest().error(new ProgressEvent('error'));
      await settle();

      expect(alerts()[0]).toContain("Can't reach the Quotes API");
      expect(author().value).toBe(AUTHOR);
      http.expectNone('/api/quotes');
    });

    it('resubmit_AfterAFailure_IsAnIntentionalNewRequestWithTheSameValues', async () => {
      postRequest().flush(null, { status: 500, statusText: 'Internal Server Error' });
      await settle();
      await clickSubmit();

      expect(status()).toBe('Creating quote…');
      expect(alerts()).toEqual([]); // the old error is cleared when the user retries
      const req = postRequest();
      expect(req.request.body).toEqual({ author: AUTHOR, text: TEXT });
      req.flush({ id: 9, author: AUTHOR, text: TEXT }, created201);
      await settle();
      expect(status()).toBe('Quote created.');
    });

    it('announcements_OneAtATime_SubmittingThenErrorNeverBothLive', async () => {
      expect(status()).toBe('Creating quote…');
      expect(alerts()).toEqual([]);
      postRequest().flush(null, { status: 500, statusText: 'Internal Server Error' });
      await settle();

      expect(status()).toBe('');
      expect(alerts()).toHaveLength(1);
    });
  });

  // ================= Open / close focus =================
  describe('transient failures stay retryable', () => {
    it('500_UserSubmitsAgainWithoutEditing_SendsANewPost', async () => {
      await open();
      await signIn();
      await fill(AUTHOR, TEXT);
      await clickSubmit();
      postRequest().flush(null, { status: 500, statusText: 'Internal Server Error' });
      await settle();

      await clickSubmit();

      postRequest().flush({ id: 5, author: AUTHOR, text: TEXT }, created201);
      await settle();
      expect(created).toBe(1);
    });
  });

  describe('opening and closing', () => {
    it('cancel_DiscardsTheDraftClosesAndReturnsFocusToTheTrigger', async () => {
      await open();
      await fill(AUTHOR, TEXT);
      await blur(author());

      cancelButton().click();
      await settle();

      expect(maybe('form')).toBeNull();
      expect(active()).toBe(trigger());
      await open();
      expect(author().value).toBe('');
      expect(maybe('.error')).toBeNull();
    });

    it('toggle_Collapse_KeepsTheDraftForWhenTheFormIsOpenedAgain', async () => {
      await open();
      await fill(AUTHOR, TEXT);
      trigger().click();
      await settle();
      expect(maybe('form')).toBeNull();

      await open();
      expect(author().value).toBe(AUTHOR);
      expect(text().value).toBe(TEXT);
    });

    it('buttons_AreNativeButtonElements_SoEnterAndSpaceActivateThem', async () => {
      await open();
      for (const b of [trigger(), submitButton(), cancelButton()]) {
        expect(b.tagName).toBe('BUTTON');
        expect(b.getAttribute('role')).toBeNull();
      }
      expect(submitButton().type).toBe('submit');
      expect(cancelButton().type).toBe('button');
    });

    it('textarea_IsANativeTextareaSoEnterInsertsANewLine', async () => {
      await open();
      expect(text().tagName).toBe('TEXTAREA');
      // The form has a native submit button, so Enter in the single-line Author input submits it.
      expect(one('form.form').contains(author())).toBe(true);
      expect(author().type).toBe('text');
    });
  });
});

describe('QuotesExplorer with QuoteCreate (mocked HTTP, jsdom)', () => {
  const QUOTES: Quote[] = [
    { id: 1, author: 'Ada Lovelace', text: 'First.' },
    { id: 2, author: 'Grace Hopper', text: 'Second.' },
  ];
  let fixture: ComponentFixture<QuotesExplorer>;
  let http: HttpTestingController;
  let auth: AuthService;

  beforeEach(async () => {
    TestBed.configureTestingModule({
      providers: [
        provideZonelessChangeDetection(),
        provideHttpClient(withInterceptors([authInterceptor])),
        provideHttpClientTesting(),
        provideRouter([]),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    auth = TestBed.inject(AuthService);
    fixture = TestBed.createComponent(QuotesExplorer);
    http.expectOne((r) => r.method === 'GET' && r.url === '/api/quotes').flush(QUOTES);
    await fixture.whenStable();
  });

  afterEach(() => {
    auth.logout();
    http.verify();
  });

  const el = (): HTMLElement => fixture.nativeElement;
  const cards = (): string[] =>
    Array.from(el().querySelectorAll('.card .author')).map((n) => n.textContent!.trim());

  async function createOne(): Promise<void> {
    auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
    http.expectOne(LOGIN_URL).flush({ access_token: FAKE_TOKEN, expires_in: 900 });
    el().querySelector<HTMLButtonElement>('button[aria-expanded]')!.click();
    await fixture.whenStable();
    for (const [selector, value] of [
      ['input[formcontrolname="author"]', 'Kavin'],
      ['textarea', 'Small improvements lead to big results.'],
    ] as const) {
      const control = el().querySelector<HTMLInputElement | HTMLTextAreaElement>(selector)!;
      control.value = value;
      control.dispatchEvent(new Event('input'));
    }
    await fixture.whenStable();
    el().querySelector<HTMLButtonElement>('form.form button[type="submit"]')!.click();
    await fixture.whenStable();
    http
      .expectOne((r) => r.method === 'POST' && r.url === '/api/quotes')
      .flush({ id: 3, author: 'Kavin', text: 'Small improvements lead to big results.' }, { status: 201, statusText: 'Created' });
    await fixture.whenStable();
  }

  it('listRefresh_AfterCreation_ReloadsPageOneOnceAndShowsEachQuoteExactlyOnce', async () => {
    await createOne();

    const reload = http.expectOne((r) => r.method === 'GET' && r.url === '/api/quotes');
    expect(reload.request.params.get('page')).toBe('1');
    expect(reload.request.params.get('size')).toBe('20');
    reload.flush([...QUOTES, { id: 3, author: 'Kavin', text: 'Small improvements lead to big results.' }]);
    await fixture.whenStable();

    expect(cards()).toEqual(['Ada Lovelace', 'Grace Hopper', 'Kavin']);
    expect(el().querySelector('output.status')!.textContent!.trim()).toBe('Quote created.');
  });

  it('listRefresh_NewQuoteNotOnPageOne_StatusIdentifiesTheCreatedQuote', async () => {
    await createOne();

    http.expectOne((r) => r.method === 'GET' && r.url === '/api/quotes').flush(QUOTES); // new quote absent
    await fixture.whenStable();

    const status = el().querySelector('output.status')!.textContent!.trim();
    expect(status).toContain('number 3 by Kavin');
    expect(status).toContain('not displayed here');
  });

  it('listRefresh_NewQuoteIsDisplayed_StatusStaysShort', async () => {
    await createOne();

    http
      .expectOne((r) => r.method === 'GET' && r.url === '/api/quotes')
      .flush([...QUOTES, { id: 3, author: 'Kavin', text: 'Small improvements lead to big results.' }]);
    await fixture.whenStable();

    expect(el().querySelector('output.status')!.textContent!.trim()).toBe('Quote created.');
  });

  it('listRefresh_FailsAfterSuccessfulCreation_ShowsTheListErrorWithoutUndoingTheCreation', async () => {
    await createOne();

    http
      .expectOne((r) => r.method === 'GET' && r.url === '/api/quotes')
      .flush(null, { status: 500, statusText: 'Internal Server Error' });
    await fixture.whenStable();

    // The list from before the create stays; the failed refresh shows as a banner above it.
    expect(el().querySelector('.refresh-failed')!.textContent).toContain("Couldn't refresh quotes");
    expect(cards()).toHaveLength(2);
    expect(el().querySelector('output.status')!.textContent!.trim()).toBe('Quote created.');
    expect(el().querySelector('form.form')).toBeNull(); // the draft is not restored: the quote exists
    http.expectNone((r) => r.method === 'POST');
  });

  it('regression_SearchAndDetailStillWorkWithTheCreateButtonPresent', async () => {
    const search = el().querySelector<HTMLInputElement>('#search')!;
    search.value = 'grace';
    search.dispatchEvent(new Event('input'));
    await fixture.whenStable();
    expect(cards()).toEqual(['Grace Hopper']);

    // Opening a quote is now navigation to the routed detail page (covered in app.routes.spec).
    expect(el().querySelector('a.card-hit')!.getAttribute('href')).toBe('/quotes/2');
  });

  it('anonymousBrowse_NoSignIn_ListLoadsAndCreateButtonIsAvailable', () => {
    expect(auth.signedIn()).toBe(false);
    expect(cards()).toHaveLength(2);
    expect(el().querySelector('button[aria-expanded]')!.textContent).toContain('Create Quote');
  });
});
