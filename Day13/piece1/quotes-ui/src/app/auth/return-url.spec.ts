import { describe, expect, it } from 'vitest';
import { DEFAULT_RETURN_URL, sanitizeReturnUrl } from './return-url';

describe('sanitizeReturnUrl', () => {
  it.each(['/quotes', '/quotes/5', '/quotes/5?x=1#top', '/quotes/2147483647'])(
    'sanitizeReturnUrl_InternalPath_%s_IsKept',
    (url) => {
      expect(sanitizeReturnUrl(url)).toBe(url);
    },
  );

  it.each([
    ['absolute https url', 'https://evil.example/quotes'],
    ['absolute http url', 'http://evil.example'],
    ['protocol-relative', '//evil.example/quotes'],
    ['backslash host', '/\\evil.example'],
    ['tab-smuggled host', '/\t/evil.example'],
    ['newline-smuggled host', '/\n/evil.example'],
    ['javascript scheme', 'javascript:alert(1)'],
    ['data scheme', 'data:text/html,x'],
    ['relative path', 'quotes/5'],
    ['empty', ''],
    ['too long', '/' + 'a'.repeat(3000)],
    ['login itself', '/login'],
    ['login with query', '/login?returnUrl=/quotes/1'],
    ['login subpath', '/login/x'],
  ])('sanitizeReturnUrl_Unsafe_%s_FallsBackToQuotes', (_name, url) => {
    expect(sanitizeReturnUrl(url)).toBe(DEFAULT_RETURN_URL);
  });

  it.each([null, undefined, 5, {}, ['/quotes/1']])(
    'sanitizeReturnUrl_NotAString_%s_FallsBackToQuotes',
    (value) => {
      expect(sanitizeReturnUrl(value)).toBe(DEFAULT_RETURN_URL);
    },
  );
});
