import { describe, expect, it } from 'vitest';
import { DEFAULT_PAGING, resolvePaging } from './dev-paging';

describe('resolvePaging', () => {
  it('resolvePaging_NoQuery_UsesTheDefaults', () => {
    expect(resolvePaging('', true)).toEqual({ page: 1, size: 20 });
  });

  it('resolvePaging_DevModeWithSize101_PassesTheInvalidSizeThroughForTheRealApiToReject', () => {
    expect(resolvePaging('?size=101', true)).toEqual({ page: 1, size: 101 });
  });

  it('resolvePaging_DevModeWithNonNumericPage_YieldsNaNSoTheApiSeesNonNumericText', () => {
    expect(Number.isNaN(resolvePaging('?page=abc', true).page)).toBe(true);
  });

  it('resolvePaging_ProductionMode_IgnoresTheQueryString', () => {
    expect(resolvePaging('?page=0&size=101', false)).toBe(DEFAULT_PAGING);
  });
});
