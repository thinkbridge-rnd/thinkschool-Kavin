// QuoteResponse.Id is a C# int and the API route is "/api/quotes/{id:int}", so the largest id the
// backend can ever match is Int32.MaxValue. A value outside 1..MAX_QUOTE_ID can never name a quote.
export const MAX_QUOTE_ID = 2_147_483_647;

// Canonical positive decimal only: no sign, no leading zero ("007" and "0" are rejected), no
// whitespace, no exponent, no hex. One resource therefore has one URL.
const CANONICAL_POSITIVE_INTEGER = /^[1-9][0-9]{0,9}$/;

export type ParsedQuoteId =
  { readonly valid: true; readonly id: number } | { readonly valid: false };

// Validates the raw :id route parameter before any HTTP request is made. The parameter comes
// from the address bar, so it is untrusted input.
export function parseQuoteId(raw: string | null | undefined): ParsedQuoteId {
  if (typeof raw !== 'string' || !CANONICAL_POSITIVE_INTEGER.test(raw)) {
    return { valid: false };
  }
  const id = Number(raw);
  return id <= MAX_QUOTE_ID ? { valid: true, id } : { valid: false };
}
