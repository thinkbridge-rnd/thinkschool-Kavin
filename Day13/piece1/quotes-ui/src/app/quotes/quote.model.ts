// Mirrors QuotesApi.Models.QuoteResponse. GET /api/quotes returns a bare JSON array of these.
export interface Quote {
  readonly id: number;
  readonly author: string;
  readonly text: string;
}

// GET /api/quotes/{id} returns the same QuoteResponse record, verified against source and the
// live API (Day13/piece2/evidence/initial). An alias keeps call sites honest: if the backend
// ever adds detail-only fields, this is the one place to widen.
export type QuoteDetail = Quote;

// Body of POST /api/quotes (QuotesApi.Models.CreateQuoteRequest). Exactly two fields: the owner
// comes from the bearer token on the server, and the id is assigned by the database.
export interface CreateQuoteRequest {
  readonly author: string;
  readonly text: string;
}

// Field names the API reports in a 400 ValidationProblem "errors" object (Quote.Create).
export type QuoteField = 'author' | 'text';
export type QuoteFieldErrors = Readonly<Partial<Record<QuoteField, readonly string[]>>>;
