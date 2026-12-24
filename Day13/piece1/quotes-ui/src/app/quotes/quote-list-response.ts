import { MAX_QUOTE_ID } from './quote-id';
import { Quote } from './quote.model';

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

// HttpClient.get<Quote[]>() is a compile-time promise only: generics are erased, so a 200 body
// of any shape is handed over as "Quote[]". This is the runtime check at that boundary.
// QuoteResponse on the backend is { int Id, string Author, string Text }, and ids are database
// generated (1..Int32.MaxValue). Extra fields are ignored and not copied.
function toQuote(item: unknown): Quote | null {
  if (!isRecord(item)) {
    return null;
  }
  const { id, author, text } = item;
  if (
    typeof id !== 'number' ||
    !Number.isInteger(id) ||
    id < 1 ||
    id > MAX_QUOTE_ID ||
    typeof author !== 'string' ||
    typeof text !== 'string'
  ) {
    return null;
  }
  return Object.freeze({ id, author, text });
}

// All or nothing: one bad item rejects the whole response, because a partly trusted list could
// hide that the contract changed. Returns null for "not the documented contract"; an empty array
// is valid. Nothing is defaulted (a missing author is never turned into '').
export function parseQuoteList(body: unknown): readonly Quote[] | null {
  if (!Array.isArray(body)) {
    return null;
  }
  const quotes: Quote[] = [];
  for (const item of body) {
    const quote = toQuote(item);
    if (quote === null) {
      return null;
    }
    quotes.push(quote);
  }
  return Object.freeze(quotes);
}
