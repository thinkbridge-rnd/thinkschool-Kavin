import { QuoteDetail } from './quote.model';

// What the detail page shows. A discriminated union, so a view can never show data and an error
// together. 'invalid' means the :id never reached the API; 'not-found' means the API answered 404.
export type QuoteDetailState =
  | { readonly kind: 'loading'; readonly id: number }
  | { readonly kind: 'success'; readonly quote: QuoteDetail }
  | { readonly kind: 'invalid' }
  | { readonly kind: 'not-found'; readonly id: number }
  | { readonly kind: 'error'; readonly id: number; readonly message: string };
