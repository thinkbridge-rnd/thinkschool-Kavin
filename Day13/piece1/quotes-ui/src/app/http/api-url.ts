import { environment } from '../../environments/environment';

// All API calls go through these helpers so the base URL is decided in one place:
// '' in development (proxy, same origin) and the BFF origin in production.
export function apiUrl(path: string, base: string = environment.apiBaseUrl): string {
  return `${base.replace(/\/+$/, '')}${path}`;
}

// The one origin that may receive the user's bearer token: the configured BFF, or this page's own
// origin when no base URL is configured (development proxy).
export function trustedApiOrigin(base: string, pageOrigin: string): string {
  return base === '' ? pageOrigin : new URL(base).origin;
}

export function isTrustedApiUrl(
  requestUrl: string,
  base: string = environment.apiBaseUrl,
  pageOrigin: string = window.location.origin,
): boolean {
  let url: URL;
  try {
    url = new URL(requestUrl, pageOrigin);
  } catch {
    return false;
  }
  return url.origin === trustedApiOrigin(base, pageOrigin);
}
