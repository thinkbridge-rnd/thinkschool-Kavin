import { Routes } from '@angular/router';
import { authGuard } from './auth/auth.guard';
import { parseQuoteId } from './quotes/quote-id';

const SITE_TITLE = 'Quotes Explorer';

// Every page is lazy loaded with loadComponent + a dynamic import(), so each becomes its own
// chunk fetched on first navigation. The list page sets its own title (it shows a live count).
export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: 'quotes' },
  {
    path: 'quotes',
    loadComponent: () => import('./quotes/quotes-explorer').then((m) => m.QuotesExplorer),
  },
  {
    path: 'quotes/:id',
    canActivate: [authGuard],
    title: (route) => {
      const parsed = parseQuoteId(route.paramMap.get('id'));
      return parsed.valid
        ? `Quote #${parsed.id} · ${SITE_TITLE}`
        : `Invalid quote link · ${SITE_TITLE}`;
    },
    loadComponent: () => import('./quotes/quote-detail-page').then((m) => m.QuoteDetailPage),
  },
  {
    path: 'login',
    title: `Sign in · ${SITE_TITLE}`,
    loadComponent: () => import('./auth/login-page').then((m) => m.LoginPage),
  },
  {
    path: '**',
    title: `Page not found · ${SITE_TITLE}`,
    loadComponent: () => import('./not-found-page').then((m) => m.NotFoundPage),
  },
];
