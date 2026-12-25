# Architecture

```
Browser --HTTPS--> SWA (static Angular, Free)
Browser --HTTPS, CORS-limited--> quotes-bff (Container App, system-assigned MI)
   GET  /api/quotes, /api/quotes/{id}  --MI app token (Quotes.Read)--> quotes-api  GET /api/service/quotes[/{id}]
   POST /api/auth/login                --no token------------------> quotes-api  POST /api/auth/login
   POST /api/quotes                    --user's own bearer token----> quotes-api  POST /api/quotes (owner = user)
```

## Decisions
- **BFF, not SWA linked backend:** the Free plan has no linked backends; the browser should not hold service credentials.
- **Two kinds of caller:** reads use the BFF's own identity (app-only, read-only). User operations forward the user's JWT,
  so `can-edit-quotes` and ownership are still decided by the API. The BFF never uses its MI token for writes and never
  substitutes it when the user token is missing (it answers 401).
- **API policy `can-read-quotes-as-service`:** requires the `EntraId` scheme, no `scp` (app-only), and role `Quotes.Read`.
  `EntraPermissionMapper` derives a separate claim `quotes.service-read`; `RequiredAppRole` stays `Quotes.Write`.
  Startup validation rejects `ReadAppRole == RequiredAppRole`.
- **Reuse:** the service endpoints call the same handler methods as the public list/detail endpoints (no duplicated query logic).
  The public anonymous GETs are unchanged.
- **Outbound restriction:** fixed base address from validated config (https, or loopback http), no redirects, paths built only from
  validated ints. Page size is capped at 100 (API `PaginationRules.MaxSize`).
- **CORS:** exact origins from config (SWA origin and `http://localhost:4200`); wildcards or trailing slashes stop startup.
- **Frontend:** `environment.apiBaseUrl` is `''` in dev (proxy) and the BFF origin in production (`fileReplacements`).
  The auth interceptor adds the bearer token only when the request origin equals that configured origin and the path is under
  `/api/` but not `/api/auth/`.
- **Static prerender:** `/`, `/quotes`, `/login` are prerendered at build time (`@angular/ssr`, `outputMode: static`); the list is prerendered as a loading
  skeleton and the data is always fetched in the browser. Guarded and unknown routes use `/index.csr.html`. See lighthouse-results.md.
- **Nav refresh button:** lives in the shell, shown only on `/quotes`, calls the existing `QuotesStore.refresh()` (switchMap, so no
  stale response wins). A guard ignores a second click before the button is disabled.

## What breaks if contracts change
- Renaming the `Quotes.Read` role or changing `EntraId:ReadAppRole`: the BFF gets 403 and the list shows the error state.
- Removing the BFF client ID from `EntraId__AllowedClientIds__0`: BFF reads get 401.
- Changing the quote JSON shape: the Angular list parser rejects it ("unexpected response").
- Changing the SWA origin: CORS must be updated in `appsettings.json` or an env var.
