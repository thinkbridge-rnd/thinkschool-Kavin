import { Component, inject } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { ActivatedRoute, RouterLink } from '@angular/router';
import {
  Observable,
  Subject,
  catchError,
  combineLatest,
  map,
  of,
  startWith,
  switchMap,
} from 'rxjs';
import { toApiError } from '../http/api-error';
import { QuoteDetailState } from './quote-detail-state';
import { parseQuoteId } from './quote-id';
import { QuotesService } from './quotes.service';

const MISMATCH_MESSAGE =
  'The Quotes API sent back a different quote than the one you asked for. Please try again.';

// Routed detail page for /quotes/:id (lazy loaded, behind authGuard).
@Component({
  selector: 'app-quote-detail-page',
  imports: [RouterLink],
  templateUrl: './quote-detail-page.html',
  styleUrl: './quote-detail-page.css',
})
export class QuoteDetailPage {
  private readonly route = inject(ActivatedRoute);
  private readonly quotes = inject(QuotesService);

  // "Try again" re-runs the request for the id currently in the URL, never a remembered one.
  private readonly retry$ = new Subject<void>();

  // paramMap re-emits when only :id changes (/quotes/1 -> /quotes/2 reuses this component), and
  // switchMap unsubscribes from the previous request, which cancels it at the HTTP layer. So a
  // slow response for the old id can never overwrite the state of the new one. Failures become
  // state values inside the inner stream, so the outer stream survives them.
  readonly state = toSignal(
    combineLatest([
      this.route.paramMap.pipe(map((params) => parseQuoteId(params.get('id')))),
      this.retry$.pipe(startWith(undefined)),
    ]).pipe(switchMap(([parsed]) => this.load(parsed))),
    { requireSync: true },
  );

  retry(): void {
    this.retry$.next();
  }

  private load(parsed: ReturnType<typeof parseQuoteId>): Observable<QuoteDetailState> {
    if (!parsed.valid) {
      return of({ kind: 'invalid' }); // zero HTTP requests for a malformed or out-of-range id
    }
    const { id } = parsed;
    return this.quotes.getQuoteById(id).pipe(
      // A 200 whose id is not the one requested is a contract violation, not a 404 and not worth
      // retrying automatically. Show a friendly error (with the manual Try again button) and never
      // render the quote, so the URL, title and content can never disagree.
      map((quote): QuoteDetailState =>
        quote.id === id
          ? { kind: 'success', quote }
          : { kind: 'error', id, message: MISMATCH_MESSAGE },
      ),
      catchError((error: unknown) => {
        const apiError = toApiError(error);
        return of<QuoteDetailState>(
          apiError.kind === 'not-found'
            ? { kind: 'not-found', id }
            : { kind: 'error', id, message: apiError.userMessage },
        );
      }),
      startWith<QuoteDetailState>({ kind: 'loading', id }),
    );
  }
}
