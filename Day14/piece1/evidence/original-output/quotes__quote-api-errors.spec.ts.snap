import { HttpErrorResponse } from '@angular/common/http';
import { describe, it, expect } from 'vitest';
import { classifyCreateFailure, parseFieldErrors } from './quote-api-errors';

const http = (status: number, error: unknown = null): HttpErrorResponse =>
  new HttpErrorResponse({ status, error, url: '/api/quotes' });

describe('parseFieldErrors', () => {
  it('parseFieldErrors_BothFields_ReturnsBothMessageLists', () => {
    const body = { errors: { author: ['Author is required.'], text: ['Text is required.'] } };
    expect(parseFieldErrors(body)).toEqual({
      author: ['Author is required.'],
      text: ['Text is required.'],
    });
  });

  it.each([
    ['null', null],
    ['a string', 'nope'],
    ['a number', 7],
    ['an array', []],
    ['no errors key', { title: 'x' }],
    ['errors as a string', { errors: 'bad' }],
    ['errors as null', { errors: null }],
  ])('parseFieldErrors_%s_ReturnsEmpty', (_name, body) => {
    expect(parseFieldErrors(body)).toEqual({});
  });

  it('parseFieldErrors_UnknownFieldsAndNonStringItems_AreDropped', () => {
    const body = {
      errors: { author: ['ok', 5, null, '  ', { x: 1 }], text: 'not an array', ownerId: ['x'] },
    };
    expect(parseFieldErrors(body)).toEqual({ author: ['ok'] });
  });

  it('parseFieldErrors_VeryLongOrManyMessages_AreLimited', () => {
    const body = { errors: { author: ['a'.repeat(500), 'b', 'c', 'd'] } };
    const parsed = parseFieldErrors(body);
    expect(parsed.author).toHaveLength(3);
    expect(parsed.author![0]).toHaveLength(200);
  });
});

describe('classifyCreateFailure', () => {
  it('classify_400_ReturnsValidationWithFields', () => {
    const f = classifyCreateFailure(http(400, { errors: { text: ['Text is required.'] } }));
    expect(f).toMatchObject({ kind: 'validation', fields: { text: ['Text is required.'] } });
  });

  it('classify_400WithUnexpectedBody_ReturnsValidationWithNoFields', () => {
    const f = classifyCreateFailure(http(400, '<html>oops</html>'));
    expect(f).toMatchObject({ kind: 'validation', fields: {} });
  });

  it('classify_401_ReturnsUnauthorized', () => {
    expect(classifyCreateFailure(http(401)).kind).toBe('unauthorized');
  });

  it('classify_403_ReturnsForbiddenWithPermissionMessage', () => {
    const f = classifyCreateFailure(http(403));
    expect(f.kind).toBe('forbidden');
    expect(f).toMatchObject({ message: expect.stringContaining("isn't allowed") });
  });

  it.each([
    [0, "Can't reach the Quotes API"],
    [500, 'ran into a problem'],
    [503, 'temporarily unavailable'],
  ])('classify_%i_SaysOutcomeIsUnknownAndNeverShowsTheBody', (status, fragment) => {
    const f = classifyCreateFailure(http(status, { detail: 'SQLite error 5: database is locked' }));
    expect(f.kind).toBe('unknown-outcome');
    const message = (f as { message: string }).message;
    expect(message).toContain(fragment);
    expect(message).toContain('Check the list first');
    expect(message).not.toMatch(/sqlite|locked/i);
  });

  it('classify_NonHttpError_IsUnknownOutcome', () => {
    expect(classifyCreateFailure(new Error('boom')).kind).toBe('unknown-outcome');
  });
});
