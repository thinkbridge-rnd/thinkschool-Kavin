import { describe, expect, it } from 'vitest';
import { apiUrl, isTrustedApiUrl } from './api-url';

const BFF = 'https://quotes-bff.example.test';
const PAGE = 'https://app.example.test';

describe('apiUrl', () => {
  it('apiUrl_EmptyBase_StaysRelativeForTheDevProxy', () => {
    expect(apiUrl('/api/quotes', '')).toBe('/api/quotes');
  });

  it('apiUrl_BffBase_PrefixesTheBffOrigin_WithoutDoubleSlash', () => {
    expect(apiUrl('/api/quotes', BFF)).toBe(`${BFF}/api/quotes`);
    expect(apiUrl('/api/quotes', `${BFF}/`)).toBe(`${BFF}/api/quotes`);
  });
});

describe('isTrustedApiUrl', () => {
  it('isTrustedApiUrl_Production_AcceptsOnlyTheBffOrigin', () => {
    expect(isTrustedApiUrl(`${BFF}/api/quotes`, BFF, PAGE)).toBe(true);
    expect(isTrustedApiUrl('/api/quotes', BFF, PAGE)).toBe(false); // page origin has no API
    expect(isTrustedApiUrl('https://evil.example/api/quotes', BFF, PAGE)).toBe(false);
    expect(isTrustedApiUrl(`${BFF}.evil.example/api/quotes`, BFF, PAGE)).toBe(false);
    expect(isTrustedApiUrl('http://quotes-bff.example.test/api/quotes', BFF, PAGE)).toBe(false);
  });

  it('isTrustedApiUrl_Development_AcceptsOnlyThePageOrigin', () => {
    expect(isTrustedApiUrl('/api/quotes', '', PAGE)).toBe(true);
    expect(isTrustedApiUrl(`${BFF}/api/quotes`, '', PAGE)).toBe(false);
    expect(isTrustedApiUrl('//evil.example/api/quotes', '', PAGE)).toBe(false);
  });
});
