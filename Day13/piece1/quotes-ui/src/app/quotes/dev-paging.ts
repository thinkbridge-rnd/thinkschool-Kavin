export interface Paging {
  readonly page: number;
  readonly size: number;
}

export const DEFAULT_PAGING: Paging = { page: 1, size: 20 };

// Development-only way to send a deliberately invalid page or size through the real Angular HTTP
// pipeline, so a genuine backend 400 can be seen in the UI (for example /?size=101 or /?page=abc).
// The UI itself never offers invalid values. In a production build devMode is false and this
// returns the defaults, so the query string cannot change what the app requests.
export function resolvePaging(search: string, devMode: boolean): Paging {
  if (!devMode) {
    return DEFAULT_PAGING;
  }
  const query = new URLSearchParams(search);
  const page = query.get('page');
  const size = query.get('size');
  return {
    page: page === null ? DEFAULT_PAGING.page : Number(page),
    size: size === null ? DEFAULT_PAGING.size : Number(size),
  };
}
