import { Component, ElementRef, computed, inject, signal, viewChild } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import {
  IsActiveMatchOptions,
  NavigationEnd,
  Router,
  RouterLink,
  RouterLinkActive,
  RouterOutlet,
} from '@angular/router';
import { filter } from 'rxjs';
import { AuthService } from './auth/auth.service';
import { QuotesStore } from './quotes/quotes-store';

// The application shell: header, skip link and the router outlet every page renders into.
@Component({
  selector: 'app-root',
  imports: [RouterLink, RouterLinkActive, RouterOutlet],
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  private readonly router = inject(Router);
  protected readonly auth = inject(AuthService);
  private readonly store = inject(QuotesStore);

  private readonly main = viewChild.required<ElementRef<HTMLElement>>('main');
  // Where "Sign in" returns to: the page the user is on right now.
  protected readonly currentUrl = signal(this.router.url);

  // The refresh button belongs to the list only (not /quotes/1, /login or unknown routes).
  protected readonly showRefresh = computed(() => this.currentUrl().split(/[?#]/)[0] === '/quotes');
  protected readonly refreshing = this.store.loading;

  // The same store call the list page uses: one request, no page reload, search and paging kept.
  // The button is disabled while a request is in flight, so repeated clicks cannot stack requests.
  protected refresh(): void {
    // Two clicks in the same task both arrive before the disabled attribute is rendered.
    if (this.refreshing()) {
      return;
    }
    this.store.refresh();
  }

  // The Quotes link means "the list", not "anything under /quotes": exact path match so it is not
  // current on /quotes/1. Query string and fragment are ignored so /quotes?size=5 still counts.
  protected readonly listLinkMatch: IsActiveMatchOptions = {
    paths: 'exact',
    queryParams: 'ignored',
    fragment: 'ignored',
    matrixParams: 'ignored',
  };

  constructor() {
    let first = true;
    this.router.events
      .pipe(
        filter((event): event is NavigationEnd => event instanceof NavigationEnd),
        takeUntilDestroyed(),
      )
      .subscribe((event) => {
        this.currentUrl.set(event.urlAfterRedirects);
        // A single-page app does not reload, so keyboard and screen reader users would stay
        // focused on a link that no longer exists. Moving focus to <main> after each navigation
        // (but not on the first page load) mirrors what a full page load does.
        if (first) {
          first = false;
          return;
        }
        this.main().nativeElement.focus({ preventScroll: true });
      });
  }

  protected signOut(): void {
    this.auth.logout();
    // A protected page must not stay on screen after sign-out; the list is public.
    void this.router.navigateByUrl('/quotes');
  }
}
