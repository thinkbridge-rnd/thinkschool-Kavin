import { describe, expect, it } from 'vitest';
import { MAX_QUOTE_ID, parseQuoteId } from './quote-id';

describe('parseQuoteId', () => {
  it.each([
    ['1', 1],
    ['42', 42],
    ['2147483647', MAX_QUOTE_ID],
  ])('parseQuoteId_ValidId_%s_ReturnsTheNumber', (raw, expected) => {
    expect(parseQuoteId(raw)).toEqual({ valid: true, id: expected });
  });

  it.each([
    ['null', null],
    ['undefined', undefined],
    ['empty', ''],
    ['whitespace', ' '],
    ['letters', 'abc'],
    ['zero', '0'],
    ['negative', '-1'],
    ['plus sign', '+1'],
    ['decimal', '1.5'],
    ['exponent', '1e3'],
    ['hex', '0x10'],
    ['leading zero', '007'],
    ['padded', ' 7'],
    ['trailing text', '7abc'],
    ['one past int32', '2147483648'],
    ['far out of range', '99999999999999999999'],
    ['sql-looking', '1 OR 1=1'],
    ['path traversal', '../1'],
    ['full-width digit', '１'],
  ])('parseQuoteId_Invalid_%s_IsRejected', (_name, raw) => {
    expect(parseQuoteId(raw)).toEqual({ valid: false });
  });
});
