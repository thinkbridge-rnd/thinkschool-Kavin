# AGENT-OUTPUT: original generated implementation (Day 14 Piece 1)

This is the **original output of the implementation phase**, written before any independent review or
correction. Nothing in it was edited afterwards. The complete source is preserved byte-for-byte in
`evidence/original-output/` (checksums in `SHA256SUMS.txt`); the two files you asked to see most
(the component and its template) are also embedded below, copied programmatically from those snapshots.

Brief: [AGENT-BRIEF.md](AGENT-BRIEF.md). Branch `day14-piece1`, baseline `eb8e4c4`. No commit was made.

## 1. What was generated

An accessible, typed **Reactive Form** for `POST /api/quotes`, added to the existing Day 13 Quotes
Explorer (`Day13/piece1/quotes-ui/`, the only Angular app), plus a minimal real sign-in so the form can
call the real authenticated API.

- **Create Quote** button under the hero. It opens an inline card with Author (input), Quote text (textarea),
  hints, trimmed-length counters, inline errors, **Create Quote** and **Cancel** buttons.
- **Validators** mirror `Quote.Create` on the API: trim first (with the *.NET* whitespace set), then 1..200 /
  1..1000 UTF-16 units. No native `maxlength`; no `Validators.required`/`maxLength`.
- **Sign-in** (`POST /api/auth/login`): access token in memory only, bearer attached only to same-origin,
  non-GET `/api/` requests except `/api/auth/*`. 401 expires the session and keeps the draft.
- **After a 201** the form closes, focus returns to the Create Quote button, "Quote created." is announced and
  the existing explorer `reload()` refreshes the list (its own loading/error handling is unchanged).

## 2. Source paths and immutable snapshots

All paths are under `Day13/piece1/quotes-ui/`.

| Source | Snapshot |
|---|---|
| `src/app/quotes/quote-create.ts` (new) | [`quotes__quote-create.ts.snap`](evidence/original-output/quotes__quote-create.ts.snap) |
| `src/app/quotes/quote-create.html` (new) | [`quotes__quote-create.html.snap`](evidence/original-output/quotes__quote-create.html.snap) |
| `src/app/quotes/quote-create.css` (new, 4184 bytes) | [`quotes__quote-create.css.snap`](evidence/original-output/quotes__quote-create.css.snap) |
| `src/app/quotes/quote-validators.ts` (new) | [`quotes__quote-validators.ts.snap`](evidence/original-output/quotes__quote-validators.ts.snap) |
| `src/app/quotes/quote-api-errors.ts` (new) | [`quotes__quote-api-errors.ts.snap`](evidence/original-output/quotes__quote-api-errors.ts.snap) |
| `src/app/quotes/quote.model.ts` (modified: request model) | [`quotes__quote.model.ts.snap`](evidence/original-output/quotes__quote.model.ts.snap) |
| `src/app/quotes/quotes.service.ts` (modified: `createQuote`) | [`quotes__quotes.service.ts.snap`](evidence/original-output/quotes__quotes.service.ts.snap) |
| `src/app/auth/auth.service.ts` (new) | [`auth__auth.service.ts.snap`](evidence/original-output/auth__auth.service.ts.snap) |
| `src/app/auth/auth.interceptor.ts` (new) | [`auth__auth.interceptor.ts.snap`](evidence/original-output/auth__auth.interceptor.ts.snap) |
| `src/app/auth/sign-in-form.ts/.html/.css` (new) | [`auth__sign-in-form.ts.snap`](evidence/original-output/auth__sign-in-form.ts.snap), [`auth__sign-in-form.html.snap`](evidence/original-output/auth__sign-in-form.html.snap), [`auth__sign-in-form.css.snap`](evidence/original-output/auth__sign-in-form.css.snap) |
| `src/app/forms/control-view.ts` (new: form state as signals) | [`forms__control-view.ts.snap`](evidence/original-output/forms__control-view.ts.snap) |
| `src/app/app.config.ts` (modified: interceptor) | [`app.config.ts.snap`](evidence/original-output/app.config.ts.snap) |
| `src/app/quotes/quotes-explorer.ts/.html`, `package.json` (modified) | [`modified-existing-files.patch.snap`](evidence/original-output/modified-existing-files.patch.snap) |
| Tests (new) | [`quotes__quote-validators.spec.ts.snap`](evidence/original-output/quotes__quote-validators.spec.ts.snap), [`quotes__quote-api-errors.spec.ts.snap`](evidence/original-output/quotes__quote-api-errors.spec.ts.snap), [`auth__auth.spec.ts.snap`](evidence/original-output/auth__auth.spec.ts.snap), [`quotes__quote-create.spec.ts.snap`](evidence/original-output/quotes__quote-create.spec.ts.snap) |
| Browser scripts (new, `e2e/`) | [`e2e__browser-a11y.mjs.snap`](evidence/original-output/e2e__browser-a11y.mjs.snap), [`e2e__real-backend.mjs.snap`](evidence/original-output/e2e__real-backend.mjs.snap) |

## 3. Original generated component (TypeScript)

```typescript
import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  Signal,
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
import { CreateQuoteRequest, QuoteField, QuoteFieldErrors } from './quote.model';
import { QuotesService } from './quotes.service';

let nextId = 0;

const SIGN_IN_FIRST_NOTICE = 'Sign in first, then choose Create Quote again. Your text is kept.';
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
  readonly created = output<void>();

  readonly maxAuthor = MAX_AUTHOR_LENGTH;
  readonly maxText = MAX_TEXT_LENGTH;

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
        next: () => this.onCreated(),
        error: (error: unknown) => this.onFailed(error),
      });
  }

  private onCreated(): void {
    this.submitting.set(false);
    this.form.reset();
    this.submitAttempted.set(false);
    this.serverErrors.set({});
    this.open.set(false);
    // The list is page 1 of the API (ordered by id), so the new quote may be on a later page.
    this.status.set('Quote created.');
    this.created.emit();
    this.focusAfterRender(this.trigger);
  }

  private onFailed(error: unknown): void {
    this.submitting.set(false);
    this.status.set('');
    const failure = classifyCreateFailure(error);
    switch (failure.kind) {
      case 'validation': {
        this.serverErrors.set(failure.fields);
        const first: QuoteField | null = failure.fields.author
          ? 'author'
          : failure.fields.text
            ? 'text'
            : null;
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
    afterNextRender(() => target()?.nativeElement.focus(), { injector: this.injector });
  }
}
```

## 4. Original generated template (HTML)

```html
<section class="create" aria-label="Create a quote">
  <div class="bar">
    <button
      #trigger
      type="button"
      class="btn"
      [attr.aria-expanded]="open()"
      [attr.aria-controls]="open() ? ids.panel : null"
      (click)="toggle()"
    >
      <svg viewBox="0 0 24 24" aria-hidden="true" focusable="false">
        <path d="M12 5v14M5 12h14" fill="none" stroke="currentColor" stroke-width="2.4" stroke-linecap="round" />
      </svg>
      Create Quote
    </button>
    <!-- <output> has the implicit status role. Always in the DOM so assistive technology registers it before text changes. -->
    <output class="status">{{ status() }}</output>
  </div>

  @if (open()) {
    <div class="card" [id]="ids.panel">
      <h2 [id]="ids.title">Create Quote</h2>
      <p class="intro" [id]="ids.intro">Both fields are required.</p>

      @if (auth.signedIn()) {
        <p class="session">
          You're signed in.
          <button type="button" class="link" (click)="signOut()">Sign out</button>
        </p>
      } @else {
        <div class="auth">
          @if (signInNoticeText(); as notice) {
            <p class="notice" role="alert">{{ notice }}</p>
          }
          <app-sign-in-form (signedIn)="onSignedIn()" />
        </div>
      }

      <form
        class="form"
        novalidate
        [formGroup]="form"
        [attr.aria-labelledby]="ids.title"
        [attr.aria-describedby]="ids.intro"
        [attr.aria-busy]="submitting()"
        (ngSubmit)="submit()"
      >
        <div class="field">
          <label [for]="ids.author">Author <span class="req" aria-hidden="true">*</span></label>
          <p class="hint" [id]="ids.authorHint">
            Who said it. Spaces at the start and end are ignored.
          </p>
          <input
            #authorInput
            type="text"
            formControlName="author"
            autocomplete="off"
            aria-required="true"
            [id]="ids.author"
            [readOnly]="submitting()"
            [attr.aria-invalid]="showAuthorError()"
            [attr.aria-describedby]="authorDescribedBy()"
          />
          @if (showAuthorError()) {
            <div class="error" [id]="ids.authorError">
              <span class="error-icon" aria-hidden="true">!</span>
              <span>
                @for (message of authorMessages(); track message) {
                  <span class="error-line">{{ message }}</span>
                }
              </span>
            </div>
          }
          <p class="count" [id]="ids.authorCount">{{ authorCount() }}</p>
        </div>

        <div class="field">
          <label [for]="ids.text">Quote text <span class="req" aria-hidden="true">*</span></label>
          <p class="hint" [id]="ids.textHint">
            The words themselves. Press Enter for a new line. Spaces at the start and end are
            ignored.
          </p>
          <textarea
            #textInput
            rows="5"
            formControlName="text"
            aria-required="true"
            [id]="ids.text"
            [readOnly]="submitting()"
            [attr.aria-invalid]="showTextError()"
            [attr.aria-describedby]="textDescribedBy()"
          ></textarea>
          @if (showTextError()) {
            <div class="error" [id]="ids.textError">
              <span class="error-icon" aria-hidden="true">!</span>
              <span>
                @for (message of textMessages(); track message) {
                  <span class="error-line">{{ message }}</span>
                }
              </span>
            </div>
          }
          <p class="count" [id]="ids.textCount">{{ textCount() }}</p>
        </div>

        @if (formError(); as message) {
          <div class="alert" role="alert">
            <strong>Couldn't create the quote.</strong> {{ message }}
          </div>
        }

        <div class="actions">
          <button type="submit" class="btn" [attr.aria-disabled]="submitting()">
            {{ submitting() ? 'Creating…' : 'Create Quote' }}
          </button>
          <button
            type="button"
            class="btn btn-quiet"
            [attr.aria-disabled]="submitting()"
            (click)="cancel()"
          >
            Cancel
          </button>
        </div>
      </form>
    </div>
  }
</section>
```

The stylesheet, validators, request model and service change are in the snapshots linked above.

## 5. Design decisions

- **Reactive Forms, not Signal Forms.** Signal Forms is `@experimental` in Angular 21.2 (`@angular/forms/signals`)
  and the brief asked not to adopt it just for learning. Difference in one line: Reactive Forms keep state in
  mutable `FormControl` objects that emit through observables; Signal Forms make the form model itself a signal,
  so `computed()` works on it directly.
- **Form state to signals.** Reading `control.value`, `control.touched` or `control.errors` inside `computed()`
  creates no dependency (plain properties), so under zoneless change detection the view would not update.
  `controlView()` converts `control.events` into a signal with `toSignal`.
- **.NET whitespace, not `String.trim()`.** The API calls .NET `Trim()`. JavaScript `trim()` differs for U+FEFF
  (JS removes it, .NET keeps it) and U+0085 (.NET removes it, JS keeps it). The validators use the exact
  .NET `char.IsWhiteSpace` set. This was confirmed against the real API (section 6, U+FEFF accepted, U+0085 rejected).
- **Errors appear after touch or submit**, never on open. Errors are listed first in `aria-describedby`, then the hint
  and counter. An error element exists only while it is shown, so no `aria-describedby` target ever dangles.
  `aria-controls` is set only while the panel exists.
- **Focus after render.** Focus moves with `afterNextRender`, after the render that created the error elements, so
  the description is already attached when the field receives focus.
- **`<output>` for the status region** (implicit `status` role, always in the DOM). A `<p role="status">` placed before
  `<main>` broke an existing Day 13 test that selects the first `[role="status"]`; `<output>` avoided changing that test.
- **`aria-disabled` + a code guard** instead of `disabled` on the submit button while submitting (keeps focus; the guard
  is what blocks duplicates). Inputs become `readonly` while submitting so the sent values equal the displayed draft.
- **Failure messages say the outcome is unknown** for network errors, 500 and 503: the API has no idempotency key, so the
  user is told to check the list before submitting again. POST is never retried automatically.
- **Auth scope.** Token in memory only (a reload signs out); refresh token ignored; credentials never stored.
  Interceptor policy: same origin, path under `/api/`, not `/api/auth/`, method not GET/HEAD/OPTIONS.
- **Cancel discards the draft; the Create Quote button (collapse) keeps it.**

## 6. Dependencies introduced (dev only)

| Package | Version | Licence | Why |
|---|---|---|---|
| `axe-core` | 4.14.1 (exact) | MPL-2.0 | automated accessibility rules in a real browser |
| `playwright-core` | 1.66.1 (exact) | Apache-2.0 | drives the already-installed system Chrome; **no browser was downloaded** |

No runtime dependency was added. `npm ci` was run first from the committed lockfile. `npm audit` reported advisories
in the existing tree; `npm audit fix --force` was not run and nothing unrelated was upgraded.

## 7. Initial results (all local, run on 2026-12-22, before review)

Evidence files are in `evidence/`. Labels matter: **mocked** = no real API; **real** = the unmodified Week 1 API.

| Check | Result | Kind |
|---|---|---|
| `tsc` app and spec projects | clean | local |
| Unit tests (`ng test --watch=false`, vitest + jsdom) | **232 passed, 0 failed, 0 skipped** | local; HTTP **mocked** (`HttpTestingController`) |
| Existing Day 13 tests | 79 of 79 pass, unchanged (34 explorer + 45 detail) | local, mocked |
| New tests | 153: validators 40, API-error mapping 18, auth 26, create form and explorer integration 69 | local, mocked |
| Production build | success, **0 warnings**; initial total 248.72 kB raw / 65.89 kB transfer (was 183.16 kB); budgets unchanged | local |
| Browser run, Chrome, real key presses, API **mocked** at the network layer | **53 of 53** checks pass | `evidence/browser-mocked/` |
| axe-core 4.14.1 in that browser run | 10 UI states scanned; **0 violations outside the Day 13 hero**; 1 pre-existing `region` (best-practice, moderate) finding on the hero `h1`, `.lead`, `.hint` in every state; 1 "needs review" contrast item per state | local, browser |
| Real backend (isolated throwaway instance of the unmodified API, random throwaway account) | **37 of 37** checks pass: real 401, 201 + `Location`, 400 body, boundaries, UI create end to end | `evidence/real-backend/` |
| Targeted mutation checks | 8 of 8 injected defects were caught by the suite | `evidence/mutation-checks.json` |
| `git diff --check` | clean (only LF-to-CRLF notices) | local |

axe scope: WCAG 2.0/2.1/2.2 A and AA plus best-practice rules, whole page, in Chrome, at the ten states listed in
`evidence/browser-mocked/results.json`. It is **not** a claim of "no accessibility issues": automated rules cover a
fraction of WCAG, and axe could not decide contrast over the hero gradient.

## 8. Known limitations (honest, initial)

- **No screen-reader testing** was done. axe and keyboard scripts are not a substitute.
- **Keyboard behaviour** was verified by a Playwright script with real key presses in Chrome. jsdom unit tests only check
  markup and handlers. A **manual** keyboard pass by a person has not been done.
- **Pre-existing axe finding** (Day 13 hero not inside a landmark) was reported, not fixed: it is outside this piece.
- **Contrast**: axe marked several items "needs review" (gradient hero; some sign-in text it considered overlapped). Token pair
  ratios were computed by formula (`evidence/contrast-ratios.txt`: text at least 5.5:1, focus ring at least 4.4:1, control
  edges at least 3.5:1), but a manual check in the browser is still outstanding.
- **Real server 400 through the UI** could not be produced: the client mirrors the server rules, so valid client input never
  yields a real 400. The 400 mapping is tested with bodies shaped exactly like the real 400 captured in
  `evidence/real-backend/results.json`. Real **403, 500, 503 and network failure** were not reproduced against the real API
  (mocked only). Real 401 was observed for missing token, invalid token and wrong password.
- **The "real" run used a throwaway instance** (temporary SQLite file, random signing key and account, created from
  environment variables, stopped afterwards). Your own development account and User Secrets were not read or used, so there is no
  evidence about them.
- **List refresh shows page 1 only** (API orders by id ascending). With more than 20 quotes a new quote may not be visible; the
  success message therefore says only "Quote created."
- **Sticky header overlap (observed in `evidence/browser-mocked/03-invalid.png`)**: when focus scrolls the Author field into
  view after an invalid submit, the sticky navigation bar covers the field's label and hint. The input itself and its error stay
  visible. No `scroll-margin-top` was added in this first pass.
- The opener button and the submit button share the accessible name "Create Quote" (as the brief words both); a reviewer may
  prefer distinct names.
- Token lives in memory, so a page reload signs the user out by design.
