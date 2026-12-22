import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  Signal,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { FieldTree, FormField, form, submit } from '@angular/forms/signals';
import { EmptyError, firstValueFrom } from 'rxjs';
import { AuthService } from '../auth/auth.service';
import { SignInForm } from '../auth/sign-in-form';
import { classifyCreateFailure } from './quote-api-errors';
import {
  SESSION_EXPIRED_NOTICE,
  SIGN_IN_FIRST_NOTICE,
  countText,
  createdNotListedMessage,
} from './quote-form-messages';
import { EMPTY_DRAFT, QuoteDraft, quoteSignalSchema } from './quote-signal-schema';
import { MAX_AUTHOR_LENGTH, MAX_TEXT_LENGTH, dotNetTrim, trimmedLength } from './quote-validators';
import { CreateQuoteRequest, Quote, QuoteField } from './quote.model';
import { QuotesService } from './quotes.service';

let nextId = 0;

// Error kind for a value the server rejected (400). Signal Forms keeps it on that field's
// errors() until the field's value changes.
const SERVER_ERROR = 'server';

// Create-a-quote card built with Angular Signal Forms (preview, @angular/forms/signals).
// Same behaviour, wording, styling and API calls as the Reactive Forms QuoteCreate.
@Component({
  selector: 'app-quote-create-signal',
  imports: [FormField, SignInForm],
  templateUrl: './quote-create-signal.html',
  styleUrl: './quote-create.css',
})
export class QuoteCreateSignal {
  private readonly quotesService = inject(QuotesService);
  protected readonly auth = inject(AuthService);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);

  readonly created = output<Quote>();
  readonly listedQuotes = input<readonly Quote[] | null>(null);

  readonly ids = (() => {
    const base = `quote-create-signal-${nextId++}`;
    return {
      panel: `${base}-panel`,
      title: `${base}-title`,
      intro: `${base}-intro`,
      author: `${base}-author`,
      authorHint: `${base}-author-hint`,
      authorError: `${base}-author-error`,
      authorCount: `${base}-author-count`,
      text: `${base}-text`,
      textHint: `${base}-text-hint`,
      textError: `${base}-text-error`,
      textCount: `${base}-text-count`,
    };
  })();

  // ---- the form: a writable signal model, and a field tree over it ----
  private readonly model = signal<QuoteDraft>({ ...EMPTY_DRAFT });
  readonly quoteForm: FieldTree<QuoteDraft> = form(this.model, quoteSignalSchema(() => this.quoteForm().submitting()));

  // ---- UI state (signals) ----
  readonly open = signal(false);
  readonly submitting = computed(() => this.quoteForm().submitting());
  private readonly createdAwaitingList = signal<Quote | null>(null);
  readonly formError = signal<string | null>(null);
  private readonly signInNotice = signal<string | null>(null);
  readonly status = signal('');

  // True when either field holds text. The form-version switch uses it to avoid discarding a draft.
  readonly hasDraft = computed(() => this.model().author !== '' || this.model().text !== '');

  readonly authorMessages = this.fieldMessages(this.quoteForm.author);
  readonly textMessages = this.fieldMessages(this.quoteForm.text);
  readonly showAuthorError = computed(() => this.authorMessages().length > 0);
  readonly showTextError = computed(() => this.textMessages().length > 0);

  readonly authorCount = computed(() => countText(trimmedLength(this.model().author), MAX_AUTHOR_LENGTH));
  readonly textCount = computed(() => countText(trimmedLength(this.model().text), MAX_TEXT_LENGTH));

  readonly authorDescribedBy = computed(() =>
    this.describedBy(this.showAuthorError(), this.ids.authorError, this.ids.authorHint, this.ids.authorCount),
  );
  readonly textDescribedBy = computed(() =>
    this.describedBy(this.showTextError(), this.ids.textError, this.ids.textHint, this.ids.textCount),
  );

  readonly signInNoticeText = computed(() =>
    this.auth.sessionExpired() ? SESSION_EXPIRED_NOTICE : this.signInNotice(),
  );

  private readonly trigger = viewChild<ElementRef<HTMLButtonElement>>('trigger');
  private readonly signIn = viewChild(SignInForm);

  constructor() {
    // After a create, wait for the refreshed list, then say where the new quote is when the list
    // (first page only) does not show it.
    effect(() => {
      const quote = this.createdAwaitingList();
      const listed = this.listedQuotes();
      if (quote === null || listed === null) {
        return;
      }
      untracked(() => {
        this.createdAwaitingList.set(null);
        const message = createdNotListedMessage(quote, listed);
        if (message !== null) {
          this.status.set(message);
        }
      });
    });
  }

  toggle(): void {
    if (this.open()) {
      this.open.set(false); // collapses only; the draft is kept
      return;
    }
    this.open.set(true);
    this.status.set('');
    this.focusFieldAfterRender('author');
  }

  cancel(): void {
    if (this.submitting()) {
      return;
    }
    this.formError.set(null);
    this.signInNotice.set(null);
    this.status.set('');
    this.closeAndResetForm();
    this.focusTriggerAfterRender();
  }

  onSignedIn(): void {
    this.signInNotice.set(null);
    this.status.set('Signed in.');
    this.focusFieldAfterRender('author');
  }

  signOut(): void {
    this.auth.logout();
    this.status.set('Signed out.');
    afterNextRender(() => this.signIn()?.focusEmail(), { injector: this.injector });
  }

  onSubmit(event: Event): void {
    event.preventDefault();
    this.formError.set(null);
    // submit() marks every field touched, skips the action while any error (client or server) is
    // present, and ignores a second call while the first is still running.
    void submit(this.quoteForm, {
      action: () => this.createQuote(),
      onInvalid: () => this.focusFieldAfterRender(this.quoteForm.author().invalid() ? 'author' : 'text'),
    });
  }

  // The submit action. It returns the server's field errors (or nothing) so Signal Forms can put
  // them on the right fields.
  private async createQuote() {
    if (this.auth.accessToken() === null) {
      this.signInNotice.set(SIGN_IN_FIRST_NOTICE);
      afterNextRender(() => this.signIn()?.focusEmail(), { injector: this.injector });
      return undefined;
    }

    const { author, text } = this.model();
    const request: CreateQuoteRequest = { author: dotNetTrim(author), text: dotNetTrim(text) };
    this.status.set('Creating quote…');
    try {
      const quote = await firstValueFrom(
        this.quotesService.createQuote(request).pipe(takeUntilDestroyed(this.destroyRef)),
      );
      this.onCreated(quote);
      return undefined;
    } catch (error: unknown) {
      if (error instanceof EmptyError) {
        return undefined; // the component was destroyed while the request was open
      }
      return this.onFailed(error);
    }
  }

  private onCreated(quote: Quote): void {
    this.closeAndResetForm();
    this.status.set('Quote created.');
    // A 2xx with an unreadable body still counts as created; there is just nothing to identify.
    if (typeof quote?.id === 'number') {
      this.createdAwaitingList.set(quote);
    }
    this.created.emit(quote);
    this.focusTriggerAfterRender();
  }

  private onFailed(error: unknown) {
    this.status.set('');
    const failure = classifyCreateFailure(error);
    switch (failure.kind) {
      case 'validation': {
        const fields: readonly QuoteField[] = ['author', 'text'];
        const errors = fields.flatMap((field) =>
          (failure.fields[field] ?? []).map((message) => ({
            kind: SERVER_ERROR,
            message,
            fieldTree: this.quoteForm[field],
          })),
        );
        if (errors.length === 0) {
          this.formError.set(failure.message);
        } else {
          this.focusFieldAfterRender(failure.fields.author ? 'author' : 'text');
        }
        return errors;
      }
      case 'unauthorized':
        this.auth.expireSession(); // no-op when the interceptor already did it
        this.signInNotice.set(null);
        afterNextRender(() => this.signIn()?.focusEmail(), { injector: this.injector });
        return undefined;
      case 'forbidden':
      case 'unknown-outcome':
        this.formError.set(failure.message);
        return undefined;
    }
  }

  // Close the panel first and reset after the controls are gone. Chrome fires `blur` on a focused
  // control when it is removed, and the [formField] directive turns that into touched = true. A
  // reset done before the removal would be undone, and the reopened form would show an error.
  // reset(value) clears the value, dirty AND touched; setting the model alone would not.
  private closeAndResetForm(): void {
    this.open.set(false);
    afterNextRender(() => this.quoteForm().reset({ ...EMPTY_DRAFT }), { injector: this.injector });
  }

  // Shown only after the user touched the field or tried to submit (submit() touches everything).
  // Server errors are part of errors(), so they show here and vanish when the value changes.
  private fieldMessages(field: FieldTree<string>): Signal<string[]> {
    return computed(() => {
      const state = field();
      return state.touched() ? state.errors().map((e) => e.message ?? '') : [];
    });
  }

  private describedBy(showError: boolean, errorId: string, hintId: string, countId: string): string {
    return showError ? `${errorId} ${hintId} ${countId}` : `${hintId} ${countId}`;
  }

  // Focus after the render that shows the errors, so aria-describedby already points at elements
  // that exist when a screen reader reads the newly focused field.
  private focusFieldAfterRender(field: QuoteField): void {
    afterNextRender(
      () => {
        this.quoteForm[field]().focusBoundControl({ preventScroll: true });
        // Scroll the whole field block (label, hint, control, error, count) clear of the sticky
        // navigation; focus alone only reveals the control.
        document.activeElement?.closest('.field')?.scrollIntoView?.({ block: 'nearest' });
      },
      { injector: this.injector },
    );
  }

  private focusTriggerAfterRender(): void {
    afterNextRender(() => this.trigger()?.nativeElement.focus(), { injector: this.injector });
  }
}
