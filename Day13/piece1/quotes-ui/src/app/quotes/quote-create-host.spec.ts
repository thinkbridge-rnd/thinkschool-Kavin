import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { provideZonelessChangeDetection } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { AuthService, LOGIN_URL } from '../auth/auth.service';
import { authInterceptor } from '../auth/auth.interceptor';
import { QuoteCreateHost } from './quote-create-host';

// Mocked HTTP + jsdom. The selector decides WHICH create form exists in the DOM (never both), and
// must not silently throw away typed text or switch while a POST is open.
describe('QuoteCreateHost (form version selector, mocked HTTP, jsdom)', () => {
  let fixture: ComponentFixture<QuoteCreateHost>;
  let http: HttpTestingController;
  let auth: AuthService;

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
    fixture = TestBed.createComponent(QuoteCreateHost);
  });

  afterEach(() => {
    auth.logout();
    http.verify();
  });

  const el = (): HTMLElement => fixture.nativeElement;
  const maybe = (selector: string): Element | null => el().querySelector(selector);
  const one = <T extends Element>(selector: string): T => {
    const found = el().querySelector<T>(selector);
    if (!found) {
      throw new Error(`No element for ${selector}`);
    }
    return found;
  };
  const radio = (value: string): HTMLInputElement => one<HTMLInputElement>(`input[type="radio"][value="${value}"]`);
  const opener = (): HTMLButtonElement => one<HTMLButtonElement>('button[aria-expanded]');

  async function settle(): Promise<void> {
    await fixture.whenStable();
    await new Promise<void>((resolve) => setTimeout(resolve, 0));
    await fixture.whenStable();
  }
  async function choose(value: string): Promise<void> {
    const target = radio(value);
    target.checked = true; // what a click on an unchecked radio does before `change` fires
    target.dispatchEvent(new Event('change'));
    await settle();
  }
  async function openForm(): Promise<void> {
    opener().click();
    await settle();
  }
  async function type(target: HTMLInputElement | HTMLTextAreaElement, value: string): Promise<void> {
    target.value = value;
    target.dispatchEvent(new Event('input'));
    await settle();
  }
  const authorInput = (): HTMLInputElement => one<HTMLInputElement>('input[type="text"]');
  const buttonNamed = (name: string): HTMLButtonElement =>
    Array.from(el().querySelectorAll<HTMLButtonElement>('button')).find((b) => b.textContent?.trim() === name)!;

  it('initial_Default_ShowsOnlyTheReactiveFormWithTheReactiveOptionChecked', async () => {
    await settle();

    expect(maybe('app-quote-create')).not.toBeNull();
    expect(maybe('app-quote-create-signal')).toBeNull();
    expect(radio('reactive').checked).toBe(true);
    expect(radio('signal').checked).toBe(false);
  });

  it('selector_IsAFieldsetWithALegendAndLabelledNativeRadios', async () => {
    await settle();

    expect(one('fieldset legend').textContent!.trim()).toBe('Form version');
    const labels = Array.from(el().querySelectorAll('label.choice')).map((l) => l.textContent!.trim());
    expect(labels).toEqual(['Reactive Forms', 'Signal Forms (preview)']);
    expect(el().querySelectorAll('input[type="radio"]').length).toBe(2);
  });

  it('switch_WithoutDraft_ShowsOnlyTheSignalFormAndAnnouncesIt', async () => {
    await settle();

    await choose('signal');

    expect(maybe('app-quote-create')).toBeNull();
    expect(maybe('app-quote-create-signal')).not.toBeNull();
    expect(radio('signal').checked).toBe(true);
    expect(one('output.version-status').textContent).toContain('Signal Forms (preview)');
    expect(document.activeElement).toBe(radio('signal'));
  });

  it('switch_BackAndForthWithoutDraft_StaysConsistent', async () => {
    await settle();
    await choose('signal');
    await choose('reactive');

    expect(maybe('app-quote-create')).not.toBeNull();
    expect(maybe('app-quote-create-signal')).toBeNull();
    expect(radio('reactive').checked).toBe(true);
  });

  it('switch_OpenButEmptyForm_DoesNotAskBecauseThereIsNothingToLose', async () => {
    await settle();
    await openForm();

    await choose('signal');

    expect(maybe('.confirm')).toBeNull();
    expect(maybe('app-quote-create-signal')).not.toBeNull();
  });

  for (const [from, to] of [
    ['reactive', 'signal'],
    ['signal', 'reactive'],
  ] as const) {
    it(`switch_${from}To${to}_WithADraft_AsksFirstAndChangesNothing`, async () => {
      await settle();
      if (from === 'signal') {
        await choose('signal');
      }
      await openForm();
      await type(authorInput(), 'Half-typed author');

      await choose(to);

      const confirm = one('.confirm');
      expect(confirm.getAttribute('role')).toBe('alert');
      expect(confirm.textContent).toContain('discards the text you typed');
      expect(maybe(`app-quote-create${from === 'signal' ? '-signal' : ''}`)).not.toBeNull();
      expect(authorInput().value).toBe('Half-typed author');
      expect(radio(from).checked).toBe(true);
      expect(radio(to).checked).toBe(false);
      expect(document.activeElement).toBe(buttonNamed('Keep editing'));
    });
  }

  it('confirm_KeepEditing_KeepsTheDraftAndReturnsFocusToTheSelector', async () => {
    await settle();
    await openForm();
    await type(authorInput(), 'Draft');
    await choose('signal');

    buttonNamed('Keep editing').click();
    await settle();

    expect(maybe('.confirm')).toBeNull();
    expect(authorInput().value).toBe('Draft');
    expect(maybe('app-quote-create-signal')).toBeNull();
    expect(document.activeElement).toBe(radio('reactive'));
  });

  it('confirm_Discard_SwitchesAndTheNewFormStartsEmpty', async () => {
    await settle();
    await openForm();
    await type(authorInput(), 'Draft');
    await choose('signal');

    buttonNamed('Discard and switch').click();
    await settle();

    expect(maybe('.confirm')).toBeNull();
    expect(maybe('app-quote-create')).toBeNull();
    expect(radio('signal').checked).toBe(true);
    await openForm();
    expect(authorInput().value).toBe('');
  });

  it('switch_WhileARequestIsOpen_IsBlockedAndNothingIsLost', async () => {
    await settle();
    auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
    http.expectOne(LOGIN_URL).flush({ access_token: 'fake-access-token-for-tests', refresh_token: 'x', expires_in: 900 });
    await openForm();
    await type(authorInput(), 'Kavin');
    await type(one<HTMLTextAreaElement>('textarea'), 'Some quote text.');
    one<HTMLButtonElement>('form.form button[type="submit"]').click();
    await settle();

    expect(one('fieldset').hasAttribute('disabled')).toBe(true);
    expect(el().querySelector('.help')!.textContent).toContain('unavailable while a quote is being created');
    await choose('signal'); // even a forced change event does nothing
    expect(maybe('app-quote-create-signal')).toBeNull();
    expect(maybe('.confirm')).toBeNull();

    http.expectOne((r) => r.method === 'POST').flush({ id: 1, author: 'Kavin', text: 'Some quote text.' }, { status: 201, statusText: 'Created' });
    await settle();
    expect(one('fieldset').hasAttribute('disabled')).toBe(false);
  });
  // Found in manual review: the discard prompt stayed visible after the draft it protected was gone.
  describe('obsolete discard prompt (manual-review regression), both form versions', () => {
    for (const [version, other] of [
      ['reactive', 'signal'],
      ['signal', 'reactive'],
    ] as const) {
      const tag = (name: string): string => `${name}_${version}`;
      const textArea = (): HTMLTextAreaElement => one<HTMLTextAreaElement>('textarea');
      const posts = () => http.match((r) => r.method === 'POST' && r.url === '/api/quotes');
      const activeTag = (v: string): string => (v === 'signal' ? 'app-quote-create-signal' : 'app-quote-create');

      async function startWithPendingPrompt(): Promise<void> {
        await settle();
        if (version === 'signal') {
          await choose('signal');
        }
        auth.login({ email: 'person@example.test', password: 'not-a-real-password' }).subscribe();
        http.expectOne(LOGIN_URL).flush({ access_token: 'fake-access-token-for-tests', refresh_token: 'x', expires_in: 900 });
        await openForm();
        await type(authorInput(), 'Kavin');
        await type(textArea(), 'A good engineer understands the code before trusting it.');
        await choose(other); // switch attempt: prompt appears and is left pending
        expect(maybe('.confirm')).not.toBeNull();
      }
      async function submit(): Promise<void> {
        one<HTMLButtonElement>('form.form button[type="submit"]').click();
        await settle();
      }

      it(tag('success_AfterFailedSubmitWithPendingPrompt_ClearsPromptAndStaysOnTheSameVersion'), async () => {
        await startWithPendingPrompt();

        await submit();
        const failed = posts();
        expect(failed.length).toBe(1);
        failed[0].error(new ProgressEvent('error'), { status: 0, statusText: 'Unknown Error' });
        await settle();
        expect(maybe('.confirm')).not.toBeNull(); // a failure keeps the draft, so the prompt is still valid
        expect(authorInput().value).toBe('Kavin');

        await submit();
        const ok = posts();
        expect(ok.length).toBe(1); // exactly one more POST, no duplicates
        ok[0].flush({ id: 1, author: 'Kavin', text: 'x' }, { status: 201, statusText: 'Created' });
        await settle();

        expect(maybe('form.form')).toBeNull(); // form closed
        expect(maybe('.confirm')).toBeNull(); // stale prompt removed
        expect(maybe(activeTag(version))).not.toBeNull(); // no unintended switch
        expect(maybe(activeTag(other))).toBeNull();
        expect(radio(version).checked).toBe(true);
      });

      it(tag('cancel_WithPendingPrompt_ClearsPromptWithoutSwitching'), async () => {
        await startWithPendingPrompt();

        buttonNamed('Cancel').click();
        await settle();

        expect(maybe('.confirm')).toBeNull();
        expect(maybe(activeTag(version))).not.toBeNull();
        expect(maybe(activeTag(other))).toBeNull();
        expect(radio(version).checked).toBe(true);
      });

      it(tag('failure_WithPendingPrompt_KeepsDraftAndPrompt'), async () => {
        await startWithPendingPrompt();

        await submit();
        posts()[0].flush({}, { status: 503, statusText: 'Service Unavailable' });
        await settle();

        expect(maybe('.confirm')).not.toBeNull();
        expect(authorInput().value).toBe('Kavin');
        expect(textArea().value).toContain('A good engineer');
      });

      it(tag('keepEditing_AfterPrompt_KeepsBothValues'), async () => {
        await startWithPendingPrompt();

        buttonNamed('Keep editing').click();
        await settle();

        expect(maybe('.confirm')).toBeNull();
        expect(authorInput().value).toBe('Kavin');
        expect(textArea().value).toContain('A good engineer');
      });

      it(tag('discardAndSwitch_AfterPrompt_ShowsOnlyTheOtherForm'), async () => {
        await startWithPendingPrompt();

        buttonNamed('Discard and switch').click();
        await settle();

        expect(maybe('.confirm')).toBeNull();
        expect(maybe(activeTag(other))).not.toBeNull();
        expect(maybe(activeTag(version))).toBeNull();
        expect(radio(other).checked).toBe(true);
      });
    }
  });
});
