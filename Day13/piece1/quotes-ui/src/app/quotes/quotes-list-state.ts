import { Injectable, signal } from '@angular/core';
import { Quote } from './quote.model';

// The list page is destroyed when the user opens a quote and created again on Back. This root
// store lets the new instance start from the previous search term and the last loaded page, so
// Back shows the list immediately (which also lets scroll restoration and the back view
// transition work) instead of an empty skeleton. The page still revalidates against the API on
// every visit, so the cache never replaces the server as the source of truth. In memory only.
@Injectable({ providedIn: 'root' })
export class QuotesListState {
  readonly quotes = signal<Quote[]>([]);
  readonly searchTerm = signal('');
}
