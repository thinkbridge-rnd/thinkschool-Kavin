import { RenderMode, ServerRoute } from '@angular/ssr';

// Build-time prerender (static output, no server): only the pages whose first paint does not depend
// on the user or the API. The list is prerendered in its loading state; the real data is always
// fetched in the browser. The detail route is behind the auth guard, so it, the redirect and the
// not-found page stay client-rendered.
export const serverRoutes: ServerRoute[] = [
  { path: '', renderMode: RenderMode.Prerender },
  { path: 'quotes', renderMode: RenderMode.Prerender },
  { path: 'login', renderMode: RenderMode.Prerender },
  { path: '**', renderMode: RenderMode.Client },
];
