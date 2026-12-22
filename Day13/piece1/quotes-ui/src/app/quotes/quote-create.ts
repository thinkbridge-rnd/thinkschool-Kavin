import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  Signal,
  effect,
  input,
  untracked,
  afterNextRender,
  computed,
  inject,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, ValidationErrors } from '@angular/forms';
import { AuthService } from '../auth/auth.service';
import { SignInForm } from '../auth/sign-in-form';
import { ControlView, controlView } from '../forms/control-view';
import { classifyCreateFailure } from './quote-api-errors';
import {
  MAX_AUTHOR_LENGTH,
  MAX_LENGTH_ERROR,
  MAX_TEXT_LENGTH,
  REQUIRED_ERROR,
  TrimmedMaxLengthError,
  dotNetTrim,
  trimmedLength,
  trimmedMaxLength,
  trimmedRequired,
} from './quote-validators';
import { CreateQuoteRequest, Quote, QuoteField, QuoteFieldErrors } from './quote.model';
import { QuotesService } from './quotes.service';

let nextId = 0;

const SIGN_IN_FIRST_NOTICE = 'Sign in first, then choose Submit quote again. Your text is kept.';
const SESSION_EXPIRED_NOTICE = 'Your session has expired. Sign in again to continue. Your text is kept.';

const FIELD_LABEL: Readonly<Record<QuoteField, string>> = {
  author: 'author name',
  text: 'quote text',
};

function validationMessages(
  field: QuoteField,
  max: number,
  errors: ValidationErrors | null,
): string[] {
  if (errors === null) {
    return [];
  }
  const messages: string[] = [];
  if (errors[REQUIRED_ERROR]) {
    messages.push(`Enter the ${FIELD_LABEL[field]}. It can't be empty or only spaces.`);
  }
  const tooLong = errors[MAX_LENGTH_ERROR] as TrimmedMaxLengthError | undefined;
  if (tooLong) {
    messages.push(
      `Shorten the ${FIELD_LABEL[field]} to ${max} characters or fewer. It is ${tooLong.actual} now.`,
    );
  }
  return messages;
}

function countText(length: number, max: number): string {
  return length > max
    ? `${length} of ${max} characters, ${length - max} too many`
    : `${length} of ${max} characters`;
}

// Create-a-quote card: a typed Reactive Form with trim-aware validators that mirror Quote.Create
// on the API, accessible errors, and a separate sign-in for the real POST /api/quotes.
@Component({
  selector: 'app-quote-create',
  imports: [ReactiveFormsModule, SignInForm],
  templateUrl: './quote-create.html',
  styleUrl: './quote-create.css',
})
export class QuoteCreate {
  private readonly quotesService = inject(QuotesService);
  protected readonly auth = inject(AuthService);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);

  // Emitted after the API confirmed creation (201). The explorer reloads its list.
  readonly created = output<Quote>();

  // The quotes the list currently displays (page 1), or null while it is loading or failed.
  // Used only to tell the user where a just-created quote went.
  readonly listedQuotes = input<readonly Quote[] | null>(null);

  readonly ids = (() => {
    const base = `quote-create-${nextId++}`;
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

  // No native maxlength and no Validators.required/maxLength: the API validates the TRIMMED value,
  // so padded input that is valid for the API must still be accepted here.
  readonly form = inject(NonNullableFormBuilder).group({
    author: ['', [trimmedRequired, trimmedMaxLength(MAX_AUTHOR_LENGTH)]],
    text: ['', [trimmedRequired, trimmedMaxLength(MAX_TEXT_LENGTH)]],
  });

  // ---- UI state (signals) ----
  readonly open = signal(false);
  readonly submitting = signal(false);
  private readonly submitAttempted = signal(false);
  private readonly createdAwaitingList = signal<Quote | null>(null);
  private readonly serverErrors = signal<QuoteFieldErrors>({});
  readonly formError = signal<string | null>(null);
  private readonly signInNotice = signal<string | null>(null);
  readonly status = signal('');

  // Plain control properties are not reactive; controlView() bridges control.events to signals.
  private readonly authorView = controlView(this.form.controls.author);
  private readonly textView = controlView(this.form.controls.text);

  readonly authorMessages = this.fieldMessages('author', this.authorView, MAX_AUTHOR_LENGTH);
  readonly textMessages = this.fieldMessages('text', this.textView, MAX_TEXT_LENGTH);
  readonly showAuthorError = computed(() => this.authorMessages().length > 0);
  readonly showTextError = computed(() => this.textMessages().length > 0);

  readonly authorCount = computed(() => countText(trimmedLength(this.authorView().value), MAX_AUTHOR_LENGTH));
  readonly textCount = computed(() => countText(trimmedLength(this.textView().value), MAX_TEXT_LENGTH));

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
  private readonly authorInput = viewChild<ElementRef<HTMLInputElement>>('authorInput');
  private readonly textInput = viewChild<ElementRef<HTMLTextAreaElement>>('textInput');
  private readonly signIn = viewChild(SignInForm);

  constructor() {
    // A server message describes the value that was sent. Editing the field makes it outdated.
    this.form.controls.author.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe(() => this.clearServerErrors('author'));
    this.form.controls.text.valueChanges
      .pipe(takeUntilDestroyed())
      .subscribe(() => this.clearServerErrors('text'));

    // After a create, wait for the refreshed list, then say where the new quote is when the list
    // (first page only, ordered by id) does not show it.
    effect(() => {
      const quote = this.createdAwaitingList();
      const listed = this.listedQuotes();
      if (quote === null || listed === null) {
        return;
      }
      untracked(() => {
        this.createdAwaitingList.set(null);
        if (!listed.some((q) => q.id === quote.id)) {
          this.status.set(
            `Quote created as number ${quote.id} by ${quote.author}. The list shows only the first ${listed.length} quotes, so it is not displayed here.`,
          );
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
    this.focusAfterRender(this.authorInput);
  }

  cancel(): void {
    if (this.submitting()) {
      return;
    }
    this.form.reset();
    this.submitAttempted.set(false);
    this.serverErrors.set({});
    this.formError.set(null);
    this.signInNotice.set(null);
    this.status.set('');
    this.open.set(false);
    this.focusAfterRender(this.trigger);
  }

  onSignedIn(): void {
    this.signInNotice.set(null);
    this.status.set('Signed in.');
    this.focusAfterRender(this.authorInput);
  }

  signOut(): void {
    this.auth.logout();
    this.status.set('Signed out.');
    afterNextRender(() => this.signIn()?.focusEmail(), { injector: this.injector });
  }

  submit(): void {
    if (this.submitting()) {
      return; // the API has no idempotency protection: never send a second POST while one is open
    }
    this.submitAttempted.set(true);
    this.form.markAllAsTouched();
    this.formError.set(null);

    if (this.form.invalid) {
      this.focusAfterRender(this.form.controls.author.invalid ? this.authorInput : this.textInput);
      return;
    }
    const rejected = this.firstRejectedField();
    if (rejected !== null) {
      // The server already rejected these exact values (400). Sending them again cannot succeed;
      // editing the field clears its server error and re-enables submitting.
      this.focusAfterRender(rejected === 'author' ? this.authorInput : this.textInput);
      return;
    }
    if (this.auth.accessToken() === null) {
      this.signInNotice.set(SIGN_IN_FIRST_NOTICE);
      afterNextRender(() => this.signIn()?.focusEmail(), { injector: this.injector });
      return;
    }

    const { author, text } = this.form.getRawValue();
    const request: CreateQuoteRequest = { author: dotNetTrim(author), text: dotNetTrim(text) };
    this.submitting.set(true);
    this.status.set('Creating quote…');
    this.quotesService
      .createQuote(request)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: (quote) => this.onCreated(quote),
        error: (error: unknown) => this.onFailed(error),
      });
  }

  private firstRejectedField(): QuoteField | null {
    const errors = this.serverErrors();
    return errors.author ? 'author' : errors.text ? 'text' : null;
  }

  private onCreated(quote: Quote): void {
    this.submitting.set(false);
    this.form.reset();
    this.submitAttempted.set(false);
    this.serverErrors.set({});
    this.open.set(false);
    // The list is page 1 of the API (ordered by id), so the new quote may be on a later page.
    this.status.set('Quote created.');
    // A 2xx with an unreadable body still counts as created; there is just nothing to identify.
    if (typeof quote?.id === 'number') {
      this.createdAwaitingList.set(quote);
    }
    this.created.emit(quote);
    this.focusAfterRender(this.trigger);
  }

  private onFailed(error: unknown): void {
    this.submitting.set(false);
    this.status.set('');
    const failure = classifyCreateFailure(error);
    switch (failure.kind) {
      case 'validation': {
        this.serverErrors.set(failure.fields);
        const first = this.firstRejectedField();
        if (first === null) {
          this.formError.set(failure.message);
        } else {
          this.focusAfterRender(first === 'author' ? this.authorInput : this.textInput);
        }
        break;
      }
      case 'unauthorized':
        this.auth.expireSession(); // no-op when the interceptor already did it
        this.signInNotice.set(null);
        afterNextRender(() => this.signIn()?.focusEmail(), { injector: this.injector });
        break;
      case 'forbidden':
      case 'unknown-outcome':
        this.formError.set(failure.message);
        break;
    }
  }

  private fieldMessages(field: QuoteField, view: Signal<ControlView>, max: number): Signal<string[]> {
    return computed(() => {
      const { touched, errors } = view();
      const client = touched || this.submitAttempted() ? validationMessages(field, max, errors) : [];
      return [...client, ...(this.serverErrors()[field] ?? [])];
    });
  }

  private describedBy(showError: boolean, errorId: string, hintId: string, countId: string): string {
    return showError ? `${errorId} ${hintId} ${countId}` : `${hintId} ${countId}`;
  }

  private clearServerErrors(field: QuoteField): void {
    if (this.serverErrors()[field]) {
      this.serverErrors.update(({ [field]: _removed, ...rest }) => rest);
    }
    this.formError.set(null);
  }

  // Focus after the render that shows the errors, so the field's aria-describedby already points
  // at elements that exist when a screen reader reads the newly focused field.
  private focusAfterRender(target: Signal<ElementRef<HTMLElement> | undefined>): void {
    afterNextRender(
      () => {
        const element = target()?.nativeElement;
        if (!element) {
          return;
        }
        // For a form field, scroll its whole block (label, hint, control, error, count) clear of the
        // sticky navigation. Focus alone only reveals the control, which can leave the label under the bar.
        const field = element.closest('.field');
        element.focus({ preventScroll: field !== null });
        field?.scrollIntoView?.({ block: 'nearest' });
      },
      { injector: this.injector },
    );
  }
}
