import { HttpErrorResponse } from '@angular/common/http';
import { ApiError } from '../http/api-error';
import { QuoteField, QuoteFieldErrors } from './quote.model';

const FIELDS: readonly QuoteField[] = ['author', 'text'];
const MAX_MESSAGES_PER_FIELD = 3;
const MAX_MESSAGE_LENGTH = 200;

// Reads the "errors" object of a 400 ValidationProblem: { "author": ["..."], "text": ["..."] }.
// The body is untrusted: anything that is not a string array under a known field is dropped, and
// messages are length-limited. Messages are rendered with interpolation, never as HTML.
export function parseFieldErrors(body: unknown): QuoteFieldErrors {
  if (typeof body !== 'object' || body === null) {
    return {};
  }
  const errors = (body as Record<string, unknown>)['errors'];
  if (typeof errors !== 'object' || errors === null) {
    return {};
  }
  const result: Partial<Record<QuoteField, readonly string[]>> = {};
  for (const field of FIELDS) {
    const raw = (errors as Record<string, unknown>)[field];
    if (!Array.isArray(raw)) {
      continue;
    }
    const messages = raw
      .filter((m): m is string => typeof m === 'string' && m.trim().length > 0)
      .slice(0, MAX_MESSAGES_PER_FIELD)
      .map((m) => m.trim().slice(0, MAX_MESSAGE_LENGTH));
    if (messages.length > 0) {
      result[field] = messages;
    }
  }
  return result;
}

export type CreateFailure =
  | { readonly kind: 'validation'; readonly fields: QuoteFieldErrors; readonly message: string }
  | { readonly kind: 'unauthorized' }
  | { readonly kind: 'forbidden'; readonly message: string }
  | { readonly kind: 'unknown-outcome'; readonly message: string };

// A POST that fails with a network error or a 5xx may or may not have saved the quote, and the API
// has no idempotency key. The message says so instead of promising nothing was saved.
const UNKNOWN_OUTCOME_ADVICE =
  'Your text is still here. Check the list first, then choose Submit quote again if it is missing.';

export function classifyCreateFailure(rawError: unknown): CreateFailure {
  // The HTTP pipeline delivers an ApiError that wraps the original response. Unwrap it so the
  // field-level validation below keeps working unchanged.
  const error = rawError instanceof ApiError ? rawError.response : rawError;
  if (!(error instanceof HttpErrorResponse)) {
    return {
      kind: 'unknown-outcome',
      message: `Something unexpected went wrong. ${UNKNOWN_OUTCOME_ADVICE}`,
    };
  }
  switch (error.status) {
    case 400:
      return {
        kind: 'validation',
        fields: parseFieldErrors(error.error),
        message: 'The server did not accept the quote. Check the fields and try again.',
      };
    case 401:
      return { kind: 'unauthorized' };
    case 403:
      return {
        kind: 'forbidden',
        message:
          "This account isn't allowed to create quotes. Ask an administrator for access. Your text is still here.",
      };
    case 0:
      return {
        kind: 'unknown-outcome',
        message: `Can't reach the Quotes API. The quote may not have been saved. ${UNKNOWN_OUTCOME_ADVICE}`,
      };
    case 503:
      return {
        kind: 'unknown-outcome',
        message: `The Quotes API is temporarily unavailable. ${UNKNOWN_OUTCOME_ADVICE}`,
      };
    default:
      return {
        kind: 'unknown-outcome',
        message:
          error.status >= 500
            ? `The Quotes API ran into a problem. ${UNKNOWN_OUTCOME_ADVICE}`
            : `The request could not be completed (HTTP ${error.status}). Your text is still here.`,
      };
  }
}
