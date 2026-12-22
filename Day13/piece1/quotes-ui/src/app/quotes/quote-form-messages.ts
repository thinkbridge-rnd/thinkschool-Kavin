import { Quote, QuoteField } from './quote.model';

// Wording shared by the Reactive Forms and Signal Forms create-quote components, so both versions
// say exactly the same thing to the user.
export const SIGN_IN_FIRST_NOTICE = 'Sign in first, then choose Submit quote again. Your text is kept.';
export const SESSION_EXPIRED_NOTICE = 'Your session has expired. Sign in again to continue. Your text is kept.';

const FIELD_LABEL: Readonly<Record<QuoteField, string>> = {
  author: 'author name',
  text: 'quote text',
};

export function requiredMessage(field: QuoteField): string {
  return `Enter the ${FIELD_LABEL[field]}. It can't be empty or only spaces.`;
}

export function tooLongMessage(field: QuoteField, max: number, actual: number): string {
  return `Shorten the ${FIELD_LABEL[field]} to ${max} characters or fewer. It is ${actual} now.`;
}

export function countText(length: number, max: number): string {
  return length > max
    ? `${length} of ${max} characters, ${length - max} too many`
    : `${length} of ${max} characters`;
}

// The list is page 1 of the API (ordered by id), so a new quote may not be on it. Returns the
// sentence that says where the quote went, or null when the list already shows it.
export function createdNotListedMessage(quote: Quote, listed: readonly Quote[]): string | null {
  return listed.some((q) => q.id === quote.id)
    ? null
    : `Quote created as number ${quote.id} by ${quote.author}. The list shows only the first ${listed.length} quotes, so it is not displayed here.`;
}
