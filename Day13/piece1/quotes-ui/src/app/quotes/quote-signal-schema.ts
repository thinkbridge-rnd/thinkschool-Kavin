import { SchemaPath, SchemaPathTree, readonly, schema, validate } from '@angular/forms/signals';
import { requiredMessage, tooLongMessage } from './quote-form-messages';
import {
  MAX_AUTHOR_LENGTH,
  MAX_LENGTH_ERROR,
  MAX_TEXT_LENGTH,
  REQUIRED_ERROR,
  trimmedLength,
} from './quote-validators';
import { QuoteField } from './quote.model';

// The Signal Forms model. Raw, untrimmed text: trimming is applied by the validators and when the
// request is built, never to what the user typed.
export interface QuoteDraft {
  author: string;
  text: string;
}

export const EMPTY_DRAFT: QuoteDraft = { author: '', text: '' };

// Not the built-in required()/maxLength(): they count untrimmed text, so "   " would pass and a
// padded value that is valid for the API would be rejected. These reuse the .NET-compatible
// trimmedLength() that the Reactive Forms version uses. The error `kind` strings are the same too.
function trimmedRules(path: SchemaPath<string>, field: QuoteField, max: number): void {
  validate(path, ({ value }) => {
    const actual = trimmedLength(value());
    if (actual === 0) {
      return { kind: REQUIRED_ERROR, message: requiredMessage(field) };
    }
    return actual > max
      ? { kind: MAX_LENGTH_ERROR, message: tooLongMessage(field, max, actual) }
      : undefined;
  });
}

// While a request is in flight the fields are read-only (not disabled), so they stay focusable and
// keep their value, exactly like the Reactive Forms version.
export function quoteSignalSchema(isSubmitting: () => boolean) {
  return schema<QuoteDraft>((path: SchemaPathTree<QuoteDraft>) => {
    trimmedRules(path.author, 'author', MAX_AUTHOR_LENGTH);
    trimmedRules(path.text, 'text', MAX_TEXT_LENGTH);
    readonly(path.author, isSubmitting);
    readonly(path.text, isSubmitting);
  });
}
