import { HttpErrorResponse } from '@angular/common/http';

export type ApiErrorKind =
  | 'validation'
  | 'bad-request'
  | 'unauthorized'
  | 'forbidden'
  | 'not-found'
  | 'network'
  | 'server'
  | 'unknown';

// The few ProblemDetails fields worth keeping (RFC 9457). "detail" is deliberately not kept for
// display: it is server-written text that must never reach a user unreviewed.
export interface ProblemSummary {
  readonly type?: string;
  readonly title?: string;
  readonly status?: number;
  readonly instance?: string;
}

export type ValidationErrors = Readonly<Record<string, readonly string[]>>;

const MAX_FIELDS = 10;
const MAX_MESSAGES_PER_FIELD = 3;
const MAX_TEXT_LENGTH = 200;

function isRecord(value: unknown): value is Record<string, unknown> {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}

function clean(text: string): string {
  return text.trim().slice(0, MAX_TEXT_LENGTH);
}

// The body is untrusted (it can be empty, HTML, or any JSON). Each property is checked at runtime.
export function readProblem(body: unknown): ProblemSummary | null {
  if (!isRecord(body)) {
    return null;
  }
  const { type, title, status, instance } = body;
  const problem: { -readonly [K in keyof ProblemSummary]: ProblemSummary[K] } = {};
  if (typeof type === 'string') problem.type = clean(type);
  if (typeof title === 'string') problem.title = clean(title);
  if (typeof status === 'number' && Number.isInteger(status)) problem.status = status;
  if (typeof instance === 'string') problem.instance = clean(instance);
  return Object.keys(problem).length > 0 ? problem : null;
}

// Reads the "errors" dictionary of a ValidationProblemDetails: { "pagination": ["..."] }.
// Anything that is not a non-empty string array is dropped; sizes are bounded.
export function readValidationErrors(body: unknown): ValidationErrors {
  if (!isRecord(body) || !isRecord(body['errors'])) {
    return {};
  }
  const result: Record<string, readonly string[]> = {};
  for (const [field, raw] of Object.entries(body['errors']).slice(0, MAX_FIELDS)) {
    if (!Array.isArray(raw)) {
      continue;
    }
    const messages = raw
      .filter((m): m is string => typeof m === 'string' && m.trim().length > 0)
      .slice(0, MAX_MESSAGES_PER_FIELD)
      .map(clean);
    if (messages.length > 0) {
      result[field] = messages;
    }
  }
  return result;
}

// The one error type the application sees after the HTTP pipeline. It keeps the original
// HttpErrorResponse (for the Day 14 form logic) but exposes only safe, typed information.
export class ApiError extends Error {
  constructor(
    readonly kind: ApiErrorKind,
    readonly status: number,
    // Friendly text for the UI. Built here from the status, never copied from a response body
    // (except one bounded validation message, which is rendered as text, never as HTML).
    readonly userMessage: string,
    readonly problem: ProblemSummary | null,
    readonly validationErrors: ValidationErrors,
    readonly response: HttpErrorResponse | null,
  ) {
    super(userMessage);
    this.name = 'ApiError';
  }
}

function kindFor(status: number, hasValidationErrors: boolean): ApiErrorKind {
  if (status === 0) return 'network';
  if (status === 400) return hasValidationErrors ? 'validation' : 'bad-request';
  if (status === 401) return 'unauthorized';
  if (status === 403) return 'forbidden';
  if (status === 404) return 'not-found';
  if (status >= 500) return 'server';
  return 'unknown';
}

function messageFor(
  kind: ApiErrorKind,
  status: number,
  validationErrors: ValidationErrors,
): string {
  switch (kind) {
    case 'network':
      return "Can't reach the Quotes API. Check that the backend is running, then try again.";
    case 'server':
      return 'The Quotes API ran into a problem. Please try again in a moment.';
    case 'unauthorized':
      return 'You need to sign in (or your session has expired). Please sign in and try again.';
    case 'forbidden':
      return "This account isn't allowed to do that.";
    case 'not-found':
      return 'The requested item was not found (HTTP 404).';
    case 'validation': {
      const first = Object.values(validationErrors)[0]?.[0];
      return first
        ? `The Quotes API did not accept this request. ${first}`
        : 'The Quotes API did not accept this request. Check it and try again.';
    }
    case 'bad-request':
      return 'The Quotes API could not understand this request. Please try again.';
    case 'unknown':
      return status > 0
        ? `The request could not be completed (HTTP ${status}).`
        : 'Something went wrong while loading quotes. Please try again.';
  }
}

export function isApiError(error: unknown): error is ApiError {
  return error instanceof ApiError;
}

// Idempotent: an ApiError passes through untouched, so mapping twice is harmless and the
// components can call it too (for example in tests that run without the interceptor).
export function toApiError(error: unknown): ApiError {
  if (error instanceof ApiError) {
    return error;
  }
  if (error instanceof HttpErrorResponse) {
    const validationErrors = readValidationErrors(error.error);
    const kind = kindFor(error.status, Object.keys(validationErrors).length > 0);
    return new ApiError(
      kind,
      error.status,
      messageFor(kind, error.status, validationErrors),
      readProblem(error.error),
      validationErrors,
      error,
    );
  }
  return new ApiError('unknown', 0, messageFor('unknown', 0, {}), null, {}, null);
}
