import {
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  Signal,
  afterNextRender,
  computed,
  inject,
  input,
  output,
  signal,
  viewChild,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { NonNullableFormBuilder, ReactiveFormsModule, Validators } from '@angular/forms';
import { controlView } from '../forms/control-view';
import { toApiError } from '../http/api-error';
import { trimmedRequired } from '../quotes/quote-validators';
import { AuthService } from './auth.service';

let nextId = 0;

// In the app the error interceptor has already turned the failure into an ApiError; a raw
// HttpErrorResponse (no interceptor) is accepted too. toApiError handles both, so the 401 message
// is not lost behind the interceptor chain.
function describeLoginError(error: unknown): string {
  switch (toApiError(error).kind) {
    case 'unauthorized':
      return 'The email or password is incorrect. Check both and try again.';
    case 'network':
      return "Can't reach the Quotes API. Check that the backend is running, then try again.";
    case 'server':
      return 'The Quotes API ran into a problem. Please try again in a moment.';
    default:
      return 'Sign-in did not work. Please try again.';
  }
}

// Minimal sign-in for the real POST /api/auth/login. It only reports success; the token lives in
// AuthService (memory). Credentials are never logged, stored or echoed back.
@Component({
  selector: 'app-sign-in-form',
  imports: [ReactiveFormsModule],
  templateUrl: './sign-in-form.html',
  styleUrl: './sign-in-form.css',
})
export class SignInForm {
  private readonly auth = inject(AuthService);
  private readonly injector = inject(Injector);
  private readonly destroyRef = inject(DestroyRef);

  readonly signedIn = output<void>();
  // Inline in the create-quote area the heading is an h3; on the login page it is the page's h1.
  readonly heading = input('Sign in to create quotes');
  readonly pageHeading = input(false);

  readonly ids = (() => {
    const base = `sign-in-${nextId++}`;
    return {
      title: `${base}-title`,
      email: `${base}-email`,
      emailError: `${base}-email-error`,
      password: `${base}-password`,
      passwordError: `${base}-password-error`,
    };
  })();

  readonly form = inject(NonNullableFormBuilder).group({
    email: ['', [trimmedRequired]],
    password: ['', [Validators.required]],
  });

  readonly submitting = signal(false);
  readonly failure = signal<string | null>(null);
  private readonly submitAttempted = signal(false);

  private readonly emailView = controlView(this.form.controls.email);
  private readonly passwordView = controlView(this.form.controls.password);

  readonly showEmailError = computed(
    () => (this.emailView().touched || this.submitAttempted()) && this.emailView().errors !== null,
  );
  readonly showPasswordError = computed(
    () =>
      (this.passwordView().touched || this.submitAttempted()) &&
      this.passwordView().errors !== null,
  );

  private readonly emailInput = viewChild<ElementRef<HTMLInputElement>>('emailInput');
  private readonly passwordInput = viewChild<ElementRef<HTMLInputElement>>('passwordInput');

  focusEmail(): void {
    this.focusAfterRender(this.emailInput);
  }

  submit(): void {
    if (this.submitting()) {
      return;
    }
    this.submitAttempted.set(true);
    this.form.markAllAsTouched();
    if (this.form.invalid) {
      this.focusAfterRender(this.form.controls.email.invalid ? this.emailInput : this.passwordInput);
      return;
    }
    this.failure.set(null);
    this.submitting.set(true);
    const { email, password } = this.form.getRawValue();
    this.auth
      .login({ email: email.trim(), password })
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe({
        next: () => {
          this.submitting.set(false);
          this.form.reset();
          this.submitAttempted.set(false);
          this.signedIn.emit();
        },
        error: (error: unknown) => {
          this.submitting.set(false);
          this.form.controls.password.reset();
          this.submitAttempted.set(false);
          this.failure.set(describeLoginError(error));
          this.focusAfterRender(this.passwordInput);
        },
      });
  }

  private focusAfterRender(target: Signal<ElementRef<HTMLInputElement> | undefined>): void {
    afterNextRender(() => target()?.nativeElement.focus(), { injector: this.injector });
  }
}
