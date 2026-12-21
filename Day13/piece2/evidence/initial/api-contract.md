# API contract evidence (initial run)

Source: `QuotesApi/Extensions/QuoteEndpointExtensions.cs`, `QuotesApi/Models/QuoteResponse.cs`. Live backend: isolated dev instance on localhost:5181 (12 seeded quotes). Raw output: `api-contract-raw.txt`, `proxy-integration.txt`.

| Request | Auth | Result |
|---|---|---|
| GET /api/quotes?page&size | none (only POST/DELETE use `CanEditQuotes`) | 200, bare JSON array of `{id, author, text}`; defaults page=1,size=10 |
| GET /api/quotes/{id:int} | none | 200 `{id, author, text}`; 404 empty body if missing |
| GET /api/quotes/999999 | none | 404 (observed) |
| GET /api/quotes/abc | none | 404 (route constraint `:int`, observed) |
| GET /api/quotes?page=99&size=20 | none | 200 `[]` (observed) |
| page=0 or size=101 | none | 400 ValidationProblem, size must be 1-100 (observed) |

- List and detail use the same `QuoteResponse(int Id, string Author, string Text)` record. Checked all 12 records: detail equals list entry for every id (0 mismatches).
- Soft delete: `QuoteDbContext` has `HasQueryFilter(q => !q.IsDeleted)` and `IsDeleted` is not in `QuoteResponse`, so deleted quotes are absent from the list and 404 on detail. Source-verified only; no soft-deleted record was created on the live backend (no user data modified).
- No createdAt/category/owner/likes/tags fields exist.
