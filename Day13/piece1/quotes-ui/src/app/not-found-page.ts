import { Component } from '@angular/core';
import { RouterLink } from '@angular/router';

// The "**" route: any URL no other route matches. The server still answers 200 for it (it serves
// index.html for every path), so this is a friendly page, not an HTTP 404.
@Component({
  selector: 'app-not-found-page',
  imports: [RouterLink],
  template: `
    <section class="page">
      <h1>Page not found</h1>
      <p>We couldn't find that page. The link may be mistyped or out of date.</p>
      <a class="btn" routerLink="/quotes">Go to all quotes</a>
    </section>
  `,
  styles: `
    .page {
      max-width: 560px;
      margin: 0 auto;
      padding: var(--space-7) var(--space-4) var(--space-8);
    }
    h1 {
      margin: 0 0 var(--space-3);
      font-size: clamp(1.8rem, 5vw, 2.4rem);
      letter-spacing: -0.02em;
      color: var(--emerald-deep);
    }
    p {
      margin: 0 0 var(--space-5);
      color: var(--text-muted);
    }
    .btn {
      display: inline-block;
      padding: 0.7rem 1.4rem;
      border-radius: var(--radius-pill);
      background: var(--emerald);
      color: var(--white);
      font-weight: 600;
      text-decoration: none;
    }
    .btn:hover {
      background: var(--emerald-deep);
    }
  `,
})
export class NotFoundPage {}
