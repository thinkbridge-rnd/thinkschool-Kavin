export const DEFAULT_RETURN_URL = '/quotes';

const MAX_LENGTH = 2048;
// Parsed against a throwaway origin: if the result points anywhere else, the input was not a
// same-origin path.
const PROBE_ORIGIN = 'https://return-url.invalid';
// ASCII control characters (tab, CR, LF, ...) are stripped by URL parsers and have been used to
// smuggle "/\t/evil.example" past naive "starts with /" checks.
const CONTROL_CHARACTERS = /[\u0000-\u001f\u007f]/;

// The returnUrl query parameter is attacker-controllable (anyone can send a link such as
// /login?returnUrl=https://evil.example). Only an internal absolute path is accepted, and never
// the login page itself (that would loop). Everything else falls back to the quotes list.
export function sanitizeReturnUrl(raw: unknown): string {
  if (typeof raw !== 'string' || raw.length === 0 || raw.length > MAX_LENGTH) {
    return DEFAULT_RETURN_URL;
  }
  if (!raw.startsWith('/') || raw.startsWith('//') || raw.includes('\\')) {
    return DEFAULT_RETURN_URL;
  }
  if (CONTROL_CHARACTERS.test(raw)) {
    return DEFAULT_RETURN_URL;
  }
  let parsed: URL;
  try {
    parsed = new URL(raw, PROBE_ORIGIN);
  } catch {
    return DEFAULT_RETURN_URL;
  }
  if (parsed.origin !== PROBE_ORIGIN) {
    return DEFAULT_RETURN_URL;
  }
  if (parsed.pathname === '/login' || parsed.pathname.startsWith('/login/')) {
    return DEFAULT_RETURN_URL;
  }
  return raw;
}
