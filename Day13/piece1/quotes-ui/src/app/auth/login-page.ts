import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { map } from 'rxjs';
import { AuthService } from './auth.service';
import { sanitizeReturnUrl } from './return-url';
import { SignInForm } from './sign-in-form';

// Route /login: the existing sign-in form (real POST /api/auth/login) as a page, plus the
// return navigation back to where the guard sent the user from.
@Component({
  selector: 'app-login-page',
  imports: [SignInForm, RouterLink],
  templateUrl: './login-page.html',
  styleUrl: './login-page.css',
})
export class LoginPage {
  private readonly router = inject(Router);
  protected readonly auth = inject(AuthService);

  // Read from the query string on every navigation, and sanitized each time: the value is
  // attacker-controllable, so only an internal path (never "//host", never /login) gets through.
  protected readonly returnUrl = toSignal(
    inject(ActivatedRoute).queryParamMap.pipe(map((q) => sanitizeReturnUrl(q.get('returnUrl')))),
    { requireSync: true },
  );

  constructor() {
    // Opening /login while already signed in has nothing to do: continue to where they were going.
    if (this.auth.accessToken() !== null) {
      void this.router.navigateByUrl(this.returnUrl(), { replaceUrl: true });
    }
  }

  protected onSignedIn(): void {
    // replaceUrl: Back from the destination must not return to the sign-in form.
    void this.router.navigateByUrl(this.returnUrl(), { replaceUrl: true });
  }
}
