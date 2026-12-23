import { HttpErrorResponse } from '@angular/common/http';
import { describe, expect, it } from 'vitest';
import { ApiError, isApiError, readProblem, readValidationErrors, toApiError } from './api-error';

const httpError = (status: number, body: unknown = null): HttpErrorResponse =>
  new HttpErrorResponse({ status, error: body, url: '/api/quotes' });

// Bodies below are copied from the real API (Day15/piece1/evidence/contract).
const REAL_VALIDATION_BODY = {
  type: 'https://tools.ietf.org/html/rfc9110#section-15.5.1',
  title: 'One or more validation errors occurred.',
  status: 400,
  errors: { pagination: ['Invalid page or size. Size must be between 1 and 100.'] },
  traceId: '00-redacted-01',
};
const REAL_SHORT_PROBLEM_BODY = {
  title: 'Invalid request',
  status: 400,
  detail: 'The request could not be processed.',
  instance: '/api/quotes',
};

describe('toApiError', () => {
  it('toApiError_RealPaginationValidationProblem_IsValidationWithTheServerMessage', () => {
    const error = toApiError(httpError(400, REAL_VALIDATION_BODY));

    expect(error.kind).toBe('validation');
    expect(error.status).toBe(400);
    expect(error.validationErrors).toEqual({
      pagination: ['Invalid page or size. Size must be between 1 and 100.'],
    });
    expect(error.userMessage).toContain('Size must be between 1 and 100.');
    expect(error.problem?.title).toBe('One or more validation errors occurred.');
    expect(error.response).toBeInstanceOf(HttpErrorResponse);
  });

  it('toApiError_RealShortProblemWithoutErrors_IsBadRequestAndNeverShowsDetail', () => {
    const error = toApiError(httpError(400, REAL_SHORT_PROBLEM_BODY));

    expect(error.kind).toBe('bad-request');
    expect(error.validationErrors).toEqual({});
    expect(error.problem).toEqual({
      title: 'Invalid request',
      status: 400,
      instance: '/api/quotes',
    });
    expect(error.userMessage).not.toContain('could not be processed');
  });

  it.each([
    [401, 'unauthorized'],
    [403, 'forbidden'],
    [404, 'not-found'],
    [0, 'network'],
    [500, 'server'],
    [502, 'server'],
    [503, 'server'],
    [504, 'server'],
    [409, 'unknown'],
    [429, 'unknown'],
  ])('toApiError_Status%i_IsKind_%s', (status, kind) => {
    expect(toApiError(httpError(status)).kind).toBe(kind);
  });

  it.each([
    ['null', null],
    ['empty string', ''],
    ['an array', []],
    ['a number', 7],
    ['an HTML page', '<html><body>Bad gateway at /srv/app/stack.cs:10</body></html>'],
  ])('toApiError_EmptyOrUnexpectedBody_%s_StillGivesASafeTypedError', (_name, body) => {
    const error = toApiError(httpError(401, body));

    expect(error.kind).toBe('unauthorized');
    expect(error.problem).toBeNull();
    expect(error.validationErrors).toEqual({});
    expect(error.userMessage).not.toContain('<');
    expect(error.userMessage).not.toContain('stack.cs');
  });

  it('toApiError_ServerErrorBodyWithStackTrace_NeverLeaksIntoTheMessage', () => {
    const error = toApiError(
      httpError(500, { title: 'Boom', detail: 'at Foo.Bar() in C:\\secret\\x.cs' }),
    );

    expect(error.kind).toBe('server');
    expect(error.userMessage).not.toContain('secret');
    expect(error.userMessage).not.toContain('Foo.Bar');
  });

  it.each([
    ['errors is a string', { errors: 'bad' }],
    ['errors is null', { errors: null }],
    ['errors is an array', { errors: ['a'] }],
    ['errors values are not arrays', { errors: { pagination: 'nope' } }],
    ['errors messages are not strings', { errors: { pagination: [1, null, {}] } }],
    ['errors messages are blank', { errors: { pagination: ['   ', ''] } }],
  ])('toApiError_Malformed400_%s_IsBadRequestNotValidation', (_name, body) => {
    const error = toApiError(httpError(400, body));

    expect(error.kind).toBe('bad-request');
    expect(error.validationErrors).toEqual({});
  });

  it('toApiError_HugeValidationBody_IsBounded', () => {
    const errors: Record<string, string[]> = {};
    for (let i = 0; i < 50; i++) errors[`f${i}`] = Array(20).fill('x'.repeat(5000));
    const result = readValidationErrors({ errors });

    expect(Object.keys(result).length).toBe(10);
    expect(
      Object.values(result).every((m) => m.length === 3 && m.every((t) => t.length === 200)),
    ).toBe(true);
  });

  it('toApiError_NotAnHttpError_IsUnknownWithAGenericMessage', () => {
    const error = toApiError(new Error('secret internals'));

    expect(error.kind).toBe('unknown');
    expect(error.response).toBeNull();
    expect(error.userMessage).not.toContain('secret');
  });

  it('toApiError_AlreadyAnApiError_ReturnsTheSameInstance', () => {
    const first = toApiError(httpError(503));

    expect(toApiError(first)).toBe(first);
    expect(isApiError(first)).toBe(true);
    expect(first).toBeInstanceOf(ApiError);
    expect(first).toBeInstanceOf(Error);
  });
});

describe('readProblem', () => {
  it('readProblem_WrongTypedFields_AreDropped', () => {
    expect(readProblem({ type: 5, title: ['x'], status: '400', instance: {} })).toBeNull();
  });

  it('readProblem_NonObjects_AreNull', () => {
    expect(readProblem(null)).toBeNull();
    expect(readProblem('x')).toBeNull();
    expect(readProblem([])).toBeNull();
  });
});
