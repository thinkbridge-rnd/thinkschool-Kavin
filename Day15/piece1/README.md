# Day 15 Piece 1: HttpClient and functional interceptors

## Objective

Connect the Day 13 and Day 14 Quotes UI (`Day13/piece1/quotes-ui`, Angular 21, standalone, zoneless, signals) to the real Week 1 Quotes API through `HttpClient`, with functional interceptors for authentication, typed error mapping and a retry policy for transient failures.

## Who did what

- **AI agent (Claude Code):** analysed the API and the UI, wrote the characterization test, the interceptors, the typed `ApiError`, the specs and the first drafts of these documents. The briefs it worked from are in [AGENT-BRIEF.md](AGENT-BRIEF.md) and [AGENT-IMPLEMENTATION-BRIEF.md](AGENT-IMPLEMENTATION-BRIEF.md).
- **Me (Kavin):** reviewed the plan and the diff, found the interceptor order mistake (below), and ran all 12 browser scenarios myself with Chrome DevTools against the real API. Screenshots and timing files are in [evidence/manual](evidence/manual/README.md).
- Automated results below were run by the agent, locally. Manual results were done by me. No result here comes from GitHub CI; there has been no CI run for this work.

## Real API contract

Pinned by [tests/quotes-api.contract.test.mjs](tests/quotes-api.contract.test.mjs) (13 tests, real API, nothing mocked). Full details: [CONTRACT.md](CONTRACT.md).

| Request | Actual response |
|---|---|
| `GET /api/quotes?page=1&size=20` | 200, a **bare array** of `{ id, author, text }`. No total or paging metadata. Past the end gives `[]`. |
| `page=0`, `page=-1`, `size=0`, `size=101` | 400 `application/problem+json`, ValidationProblemDetails with `errors.pagination` |
| `page=abc` | 400 shorter ProblemDetails (`title`, `status`, `detail`, `instance`), no `errors` |
| `GET /api/quotes/{unknown}` | 404, **empty body** |
| `POST /api/quotes` without a token | 401, **empty body** |

## Implementation summary

All source is under `Day13/piece1/quotes-ui/src/app/`.

| File | Change |
|---|---|
| `http/api-interceptors.ts` | New. The single registration list, so the order is tested. |
| `http/retry.interceptor.ts` | New. GET only, 3 retries, delays 500, 1000 and 2000 ms, on status 0, 502, 503 and 504. |
| `http/error.interceptor.ts`, `http/api-error.ts` | New. Maps every failure to one typed `ApiError` (`validation`, `bad-request`, `unauthorized`, `forbidden`, `not-found`, `network`, `server`, `unknown`). Reads ProblemDetails safely and builds user messages from the status, not from the response body. |
| `auth/auth.interceptor.ts` | Existing. Now keeps an explicit `Authorization` header, and detects a 401 through the typed error. |
| `quotes/quote-api-errors.ts` | Unwraps `ApiError.response` so the Day 14 field validation works unchanged. |
| `quotes/quotes-explorer.ts` | Uses `ApiError` for its messages. Adds a **development-only** `?page=` / `?size=` override to trigger a real 400. |
| `quotes/dev-paging.ts` | New. Returns the defaults when `isDevMode()` is false. |
| `app.config.ts` | `provideHttpClient(withInterceptors([...API_INTERCEPTORS]))` |

No backend file and no existing spec was changed. The backend is exactly as in `main`.

## Interceptor order

```ts
export const API_INTERCEPTORS: readonly HttpInterceptorFn[] = [
  authInterceptor,
  errorInterceptor,
  retryInterceptor,
];
```

A request goes first to last, then to the network. A response or failure comes back **last to first**. So the interceptor registered last is the closest to the network and sees a failure first:

```
request : auth -> error -> retry -> network
failure : network -> retry (repeats transient GET failures) -> error (maps once) -> auth
```

Retry has to be last because it needs the raw `HttpErrorResponse` to read the status. Error mapping sits just before it, so it only sees the failure after the retries are used up, and it maps once.

### The wrong assumption, and the correction

The agent first proposed `[authInterceptor, retryInterceptor, errorInterceptor]` and claimed errors would be mapped "only after retries". That was wrong. With that order, `errorInterceptor` is closest to the network, turns the 503 into an `ApiError` first, and `retryInterceptor` then receives an `ApiError`, cannot read the status, and never retries.

I caught this in my review. It was a design mistake in a proposal, not a bug that shipped. The agent then wrote a regression test that drives the real `API_INTERCEPTORS` constant and ran it with both orders. Only the order of the three functions changed between the runs.

| Order | Chain tests (8) | Evidence |
|---|---|---|
| `[auth, retry, error]` (wrong) | **5 failed, 3 passed**. The second attempt was never sent. | [ordering-BEFORE...txt](evidence/review/ordering-BEFORE-proposed-order-auth-retry-error.txt) |
| `[auth, error, retry]` (correct) | **8 passed** | [ordering-AFTER-chain-spec-only.txt](evidence/review/ordering-AFTER-chain-spec-only.txt) |

I checked the two files above before writing this table. More detail: [REVIEW.md](REVIEW.md).

## Automated results (agent, local)

| Check | Result |
|---|---|
| Angular suite, before changes | 8 files, 303 passed |
| Focused new and touched specs | 6 files, 86 passed |
| Angular suite, after changes | 14 files, **389 passed**, 0 failed (303 existing + 86 new). Re-run before this review: 389 passed in 17 s. |
| Production build | No warnings, initial total 311.95 kB, budgets unchanged. Re-run before this review: same size. |
| Real-API characterization | **13 of 13** passed. First run in Phase 2, then re-run twice more, the last time on a separate throwaway database. |
| Retry mutation checks | Making 400 retryable, retrying non-GET, and changing the last delay were each caught by the specs. |

Files: [evidence/automated](evidence/automated/README.md), [evidence/review](evidence/review/). These tests use a mocked `HttpTestingController`; the real API is covered by the Node test and by my manual run.

## Manual verification (me, in Chrome)

All screenshots and the exact observations are in [evidence/manual/README.md](evidence/manual/README.md).

| # | Scenario | Evidence |
|---|---|---|
| 01 | Empty list, `[]`, "No quotes yet" | [png](evidence/manual/01-empty-state.png) |
| 02 | Loading skeleton under "3G" | [png](evidence/manual/02-loading-state.png) |
| 03 | 12 real quotes, GET 200 | [png](evidence/manual/03-successful-quotes.png) |
| 04 | `size=101` gives 400 ValidationProblemDetails, friendly message | [png](evidence/manual/04-validation-400.png) |
| 05 | `page=abc` sent as `page=NaN` gives 400 ProblemDetails, friendly message | [png](evidence/manual/05-problem-details-400.png) |
| 06 | Four synthetic 503 responses, with backoff | [png](evidence/manual/06-retry-backoff.png), [timing](evidence/manual/06-retry-timing.json) |
| 07 | Retries exhausted, friendly error and **Try again** | [png](evidence/manual/07-retry-exhausted.png) |
| 08 | **Try again** gives a real 200 in 35 ms, 12 quotes back | [png](evidence/manual/08-recovery.png) |
| 09 | Login 200, create 201, list 200, count 12 to 13 | [png](evidence/manual/09-authenticated-post.png) |
| 10 | Quote #13 detail matches its response | [png](evidence/manual/10-quote-detail.png) |
| 11 | Quote 13 removed: detail 404 once, "Quote not found", list 200 | [png](evidence/manual/11-missing-quote.png) |
| 12 | Three synthetic 503, then a real 200 | [png](evidence/manual/12-transient-recovery.png), [timing](evidence/manual/12-transient-recovery-timing.json) |

**Synthetic versus real:** the only synthetic responses are the `503` ones in 06, 07, 08 and 12. A small fault proxy produced them (`X-Fault-Injected: true`), because stopping the API behind the Angular dev proxy can give a 500 (not tested), and the policy deliberately does not retry a 500. Every other response is from the real API.

## Retry timing: expected and measured

Times are the proxy log arrival times of each attempt (UTC): [06](evidence/manual/06-retry-timing.json), [12](evidence/manual/12-transient-recovery-timing.json).

| | Configured | 06 | 12 |
|---|---|---|---|
| Delay before retry 1 | 500 ms | 531 ms | 521 ms |
| Delay before retry 2 | 1000 ms | 1018 ms | 1017 ms |
| Delay before retry 3 | 2000 ms | 2015 ms | 2032 ms |
| Total | 3500 ms | 3564 ms | 3570 ms |

Each delay is 15 to 32 ms longer than configured. That fits the request round trip plus timer scheduling. There is no jitter, and `Retry-After` is not read (the proxy sent `Retry-After: 1` and the client ignored it, as designed).

## Failure exhaustion and recovery

- **Exhaustion (06, 07):** one list request makes four attempts (the first plus 3 retries, 3.5 s of waiting). The fourth failure becomes one `ApiError` of kind `server`, and the UI shows "The Quotes API ran into a problem. Please try again in a moment." with **Try again**.
- **Recovery (08):** **Try again** starts a fresh load, which succeeds.
- **Transient failure (12):** three failures, then success on the fourth attempt. The list loads.

## Limitations and outstanding findings

- **F1: stale "Quote created." message (Day 14 behaviour, not fixed).** In screenshot 12 the text "Quote created." is still shown after quote 13 was deleted and the list refreshed. The create form's `status` text is set once on success and is only cleared when the form is opened or cancelled, when a create fails, or when the user signs in or out. A list refresh or a deletion never clears it. This is in `quote-create.ts` and `quote-create-signal.ts`, which this work did not touch, and the Day 14 specs expect it to stay after a refresh. It does not affect the HttpClient, interceptor or retry requirements. A minimal fix is possible but I have not made it.
- I did not capture whether an error message flashes between retry attempts (scenario 12). I make no claim either way.
- Screenshot gaps: 01 does not show the status code, and 02 does not show the pending request.
- Status 0 (network failure) is covered by automated tests only. The dev proxy cannot produce it.
- The development-only paging override is tested by unit tests and seen in the dev server. I did not test a production build in the browser.
- Retry has no jitter and ignores `Retry-After`. 500 is not retried on purpose. 408 and 429 are not retried, but this API never sends them.
- The fault proxy is in [tools/fault-proxy.mjs](tools/fault-proxy.mjs). The seed and delete scripts and the credentials stay local, outside the repository.
- No GitHub CI run for this work yet.

## Reproduce (no secrets)

From `Day13/piece1/quotes-ui` (Node 24):

```powershell
npm ci
npx ng test --watch=false
npx ng build --configuration production
```

Real-API contract test: start the API on a throwaway database with random credentials and a random Base64 signing key, then run the test, exactly as in [evidence/contract/README.md](evidence/contract/README.md).

Manual run: start that API on port 5199, then start the fault proxy and `ng serve` with a temporary proxy config **outside the repo** that points `/api` at the fault proxy:

```powershell
node Day15/piece1/tools/fault-proxy.mjs 5200 5201 5199        # listen, control, API port
# temp config, for example {"/api":{"target":"http://127.0.0.1:5200","secure":false}}
npx ng serve --port 4315 --proxy-config <that temp file>
Invoke-RestMethod http://127.0.0.1:5201/mode/fail/3          # next 3 GET /api/* get a synthetic 503, then normal
Invoke-RestMethod http://127.0.0.1:5201/mode/fail/4          # 4 failures: retries are exhausted
Invoke-RestMethod http://127.0.0.1:5201/mode/normal          # restore
Invoke-RestMethod http://127.0.0.1:5201/status               # recent requests, real or INJECTED
```

Then open `http://localhost:4315/`, use `/?size=101` and `/?page=abc` for the 400 cases, and use credentials you set yourself for the sign-in and create steps. Do not commit databases, credentials or proxy config.
