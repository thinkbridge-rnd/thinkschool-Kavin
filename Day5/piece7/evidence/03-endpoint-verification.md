# Endpoint verification — deployed Quotes API (Azure Container Apps)

Run: 2026-12-15 09:25:44Z to 09:26:56Z, once, with `smoke-unauthenticated.sh`. Raw output: `01-smoke-results.txt`. Result: **25 PASS, 0 FAIL**. The base URL is not recorded anywhere in the output.

## Route inventory
The route list is taken from the source (`MapGet/MapPost/MapDelete/MapHealthChecks`) at `052e1c2` (the Piece 4 deployment commit) and at `origin/main` (`2b419a7`). Both have the same 12 routes: `/health` plus the 11 API endpoints. **The exact source commit of the deployed image is unverified.** The image tag is `azd-deploy-<timestamp>`, not a commit hash, and the active revision was created 2026-12-11T11:08:49Z. Comparing the source at two commits shows no extra routes there, but a 404 from `GET /api/does-not-exist` does not prove the deployed app has no additional endpoints; it only shows that one made-up path is not routed.

| # | Method and route | Auth | Tested by smoke | Expected | Actual | Time | Result |
|---|---|---|---|---|---|---|---|
| 1 | GET /health | anonymous | 4 requests (GET x2, HEAD, POST) | 200 / 200 / 200 / 405 | 200 / 200 / 200 / 405 | 53.824s (cold), 0.065s, 0.061s, 0.077s | PASS |
| 2 | GET /api/quotes | anonymous | list, paged, 3 invalid paging values | 200, 200, 400 x3 | 200, 200, 400 x3 | 1.548s, 0.387s, 0.251s, 0.137s, 0.083s | PASS |
| 3 | GET /api/quotes/{id} | anonymous | missing id, non-integer id | 404, 404 | 404, 404 | 0.207s, 0.088s | PASS |
| 4 | POST /api/quotes | JWT required | no token, malformed token | 401, 401 | 401, 401 | 0.064s, 0.076s | PASS (rejection only) |
| 5 | DELETE /api/quotes/{id} | JWT required | no token | 401 | 401 | 0.110s | PASS (rejection only) |
| 6 | GET /api/collections/{id} | public in source (no token needed) | missing id (no token) | 404 | 404 | 0.406s | PASS |
| 7 | POST /api/collections | JWT required | no token | 401 | 401 | 0.079s | PASS (rejection only) |
| 8 | POST /api/collections/{id}/items | JWT required | no token | 401 | 401 | 0.067s | PASS (rejection only) |
| 9 | DELETE /api/collections/{id}/items/{quoteId} | JWT required | no token | 401 | 401 | 0.081s | PASS (rejection only) |
| 10 | POST /api/auth/login | anonymous | empty body, unknown account | 400, 401 | 400, 401 | 0.086s, **9.933s** | PASS |
| 11 | POST /api/auth/refresh | refresh token | empty body, invalid token | 400, 401 | 400, 401 | 0.054s, 0.080s | PASS |
| 12 | POST /api/auth/logout | refresh token | empty body, unknown token | 400, 204 | 400, 204 | 0.122s, 0.062s | PASS |
| - | GET /api/does-not-exist | n/a | unknown route | 404 | 404 | 0.103s | PASS |

Note 1: in the source (`CollectionEndpointExtensions.cs`) `GET /api/collections/{id}` is deliberately public, so a 404 without a token is expected. Source is `origin/main`; the deployed commit is unverified.

**Scope of the 25/25 result:** 25 unauthenticated requests passed. It is not evidence that authenticated end-to-end operations work.

## Authenticated success paths
All **SKIPPED**: the API has no registration endpoint, and the deployed container runs in Production, where no user is seeded. See `02-authenticated-smoke-results.txt`. 401 responses alone do not prove the protected endpoints work end to end. That gap is real and open.

## Observed timings, and what is inferred
Observed by curl (client-side, total time) and confirmed server-side in Application Insights (`requests`, since 09:20Z, durations in ms):
- First request `GET /health`: **53.824 s** at the client. The server-side request durations are all small (`GET /health` max 114 ms), so the 53.8 s passed before the app began handling the request. *Inferred* cause: the container was scaled to zero (`minReplicas: 0`) and had to start. Start-up was not measured directly.
- `POST /api/auth/login` with an unknown account: **9.933 s** at the client; **9,876 ms** server-side. So the time is spent inside the application, not in the network or a cold start. *Inferred* cause: the dummy BCrypt check (`VerifyAgainstDummyHash`) on a 0.25 vCPU container; the CPU effect was not profiled.
- First `GET /api/quotes` 200: 1.548 s client, up to 1,457 ms server-side, then 0.387 s. *Inferred*: first-use work such as database initialisation; not investigated.
- Everything else was under 0.5 s at the client.

## Application Insights check (read-only)
Queried with `az rest` against the Application Insights query API. No telemetry configuration was changed. The query and captured results are in `05-appinsights-query.md`.
- Every smoke request appears in `requests` with the same status codes as the client saw (for example `POST /api/auth/login` 401 and 400, `GET /api/quotes/` 200 x2 and 400 x3, `GET /api/does-not-exist` 404).
- `traces`: 85 records in the window; `exceptions`: none returned.
- `GET /health` shows 57 requests in the window because the platform probes it as well as the 4 smoke requests.
- Not checked: dependency (database) spans, correlation or operation ids across records, and sampling effects beyond the configured ratio of 1.
