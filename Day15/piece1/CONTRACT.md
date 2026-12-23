# Week 1 Quotes API contract (verified against the running API)

Every fact below was observed on a real API process (ASP.NET Core 10, `Development`, isolated SQLite file, `http://127.0.0.1:5199`) and is pinned by `tests/quotes-api.contract.test.mjs`. Sanitised raw responses are in `evidence/contract/`. Source: `QuotesApi/Extensions/QuoteEndpointExtensions.cs`, `Features/Quotes/PaginationRules.cs`, `Models/QuoteResponse.cs`.

## GET /api/quotes?page=N&size=N (anonymous, no token needed)

| Item | Actual value |
|---|---|
| Success | `200`, `Content-Type: application/json; charset=utf-8` |
| Root | A **bare JSON array**. No envelope, no `total`, no `items`. |
| Pagination metadata | **None**: no body fields, no `X-Total-Count`, no `Link` header |
| Defaults | `page` = 1, `size` = 10 when omitted |
| Limits | `page >= 1`, `1 <= size <= 100` (and `(page-1)*size` must fit in int) |
| Past the end | `200` and `[]` (not an error) |
| Empty database | `200` and `[]` |

Quote object (`QuoteResponse`), exactly these three keys, camelCase:

| Field | JSON type | Notes |
|---|---|---|
| `id` | number (integer) | server assigned |
| `author` | string | non-empty |
| `text` | string | non-empty |

`IsDeleted` and the owner id are never exposed.

```json
[
  { "id": 1, "author": "Contract Author 1", "text": "Contract quote text 1." }
]
```

Because there is no total, a client cannot know the last page. It can only detect it by receiving fewer than `size` items or an empty array.

## Error contract (4xx)

All 4xx below were produced by real requests. **Two different 400 shapes exist, and some 4xx have no body at all.** A client must not assume ProblemDetails everywhere.

| Request | Status | Content-Type | Body |
|---|---|---|---|
| `page=0`, `page=-1`, `size=0`, `size=101` | 400 | `application/problem+json` | ValidationProblemDetails (below) |
| `page=abc` (not a number) | 400 | `application/problem+json` | plain ProblemDetails (below), no `errors` |
| `GET /api/quotes/{unknown id}` | 404 | none | **empty** |
| `POST /api/quotes` without token | 401 | none | **empty** (`WWW-Authenticate: Bearer`) |

ValidationProblemDetails (invalid pagination). `traceId` differs per request:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.1",
  "title": "One or more validation errors occurred.",
  "status": 400,
  "errors": { "pagination": ["Invalid page or size. Size must be between 1 and 100."] },
  "traceId": "00-...-01"
}
```

The error key is `pagination` (not `page` or `size`), with one message covering both parameters.

Plain ProblemDetails (non-numeric parameter, produced by the exception middleware). No `type`, no `errors`, no `traceId`:

```json
{ "title": "Invalid request", "status": 400, "detail": "The request could not be processed.", "instance": "/api/quotes" }
```

## Authentication facts relevant to the client

- Reads (`GET /api/quotes`, `GET /api/quotes/{id}`) are anonymous. `POST /api/quotes` needs `Authorization: Bearer <jwt>` with the `can-edit-quotes` permission.
- Token: `POST /api/auth/login` with `{ "email", "password" }` returns `{ "access_token", "refresh_token", "expires_in" }` (snake_case, seconds).

## What breaks if this contract changes

| Change | Effect on the Angular client |
|---|---|
| Array becomes `{ items, total }` | `http.get<Quote[]>` still compiles but is wrong at runtime: `quotes.length`/`@for` break silently. The test fails on `Array.isArray`. |
| Field renamed or retyped (`id` becomes string) | Compile-time types stay green, UI shows `undefined` or breaks detail lookup. The test fails on the exact key and type checks. |
| `errors.pagination` renamed | The typed ProblemDetails mapper finds no message and falls back to a generic one. |
| 404/401 gain ProblemDetails bodies | Mapping by status still works, but parsing code that assumes "no body" may misbehave. |
| Max size changes from 100 | The UI page size may start returning 400. |
