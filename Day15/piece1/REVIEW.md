# Review: interceptor registration order

## 1. The reviewer's finding (Kavin's, not mine)

My Phase 2 report proposed `withInterceptors([authInterceptor, retryInterceptor, errorInterceptor])` and said error mapping would "happen only after retries were exhausted". Kavin's code review said that is wrong. They were right. I did not find this myself, and it was a **design-review finding on a proposal, never a bug in shipped code**: nothing was released with the wrong order.

## 2. Why response order matters

`withInterceptors([A, B, C])` builds a chain. A **request** goes A, then B, then C, then the network. The **response or error** comes back the other way: network, C, B, A. The interceptor registered **last** is therefore the one closest to the network and the first to see any failure.

| Order | Closest to network | What happens to a 503 |
|---|---|---|
| `[auth, retry, error]` (proposal) | `error` | `error` maps it to `ApiError` first. `retry` then receives an `ApiError`, not an `HttpErrorResponse`, cannot read the status, and does not retry. |
| `[auth, error, retry]` (correct) | `retry` | `retry` sees the raw `HttpErrorResponse`, retries up to 3 times, and only the final failure travels on to `error`, which maps it once. |

## 3. The investigation

Instead of trusting either of us, I wrote the regression test first (`Day13/piece1/quotes-ui/src/app/http/interceptor-chain.spec.ts`) so it drives the real `API_INTERCEPTORS` constant that `app.config.ts` uses. I then ran it twice, changing only the order inside `api-interceptors.ts`.

**Before (proposed order `[auth, retry, error]`)**: `evidence/review/ordering-BEFORE-proposed-order-auth-retry-error.txt`

- 5 of 8 chain tests failed, 3 passed.
- Failing: the order assertion, "503 then success", "503 exhausted", "network 0 then success", and the "mapping only after retries" probe test.
- Cause, seen in the output: `Expected one matching request ... found none`. The second attempt never happened, so the retry never fired.
- Passing even in the wrong order: 400 mapped immediately, POST not retried, and the guard test that documents the wrong order.

**After (corrected order `[auth, error, retry]`)**: `evidence/review/ordering-AFTER-chain-spec-only.txt`

- 8 of 8 chain tests pass. The wider focused run (`evidence/automated/angular-focused-interceptor-tests.txt`) passes 86 of 86.

Nothing was weakened between the two runs. Only the order of the three functions in `api-interceptors.ts` changed. I restored the corrected file and confirmed it with `diff`.

## 4. What the regression tests prove (final behaviour)

- A transient 503 is retried, and the consumer only sees the eventual 200 (no error is emitted in between).
- Persistent 503 gives exactly 4 requests (delays 500, 1000, 2000 ms in fake time) and then **one** final `ApiError` of kind `server`.
- A probe test records where mapping happens: four raw `Http503` failures next to the network, one raw failure leaving retry, and one `ApiError` at the very end. Mapping does not occur on intermediate failures.
- A 400 validation error is mapped immediately to `validation`, with a single request.
- `[auth, retry, error]` is kept as a clearly labelled guard test showing that order sends one request and never retries.

## 5. Additional issues found by me (separate from Kavin's finding)

1. **The mapping broke the existing 401 handling (found while wiring, fixed).** `authInterceptor` is outermost. Once the error interceptor maps failures, it receives an `ApiError`, so its check `error instanceof HttpErrorResponse && status === 401` would never match and an expired session would not be cleared. Fix: it now uses `toApiError(error).kind === 'unauthorized'`, which accepts both shapes. Proven by `chain_401OnAuthorizedPost_ExpiresTheSession...` in `auth.interceptor.spec.ts`.
2. **The Day 14 form logic expected a raw `HttpErrorResponse` (fixed).** `classifyCreateFailure` now unwraps `ApiError.response` first, so field-level validation is unchanged. The 303 pre-existing tests still pass.
3. **The existing `authInterceptor` overwrote an explicit `Authorization` header (a real gap, fixed).** The brief requires explicit headers to be preserved. The new test failed first: `evidence/review/auth-explicit-header-BEFORE-fix.txt` (1 failed, 10 passed). After a one-line guard it passes.
4. **Mapping twice:** `toApiError` returns an existing `ApiError` unchanged, so the components can call it safely.

## 6. Limits of this evidence

- All of the above is automated with mocked HTTP (`HttpTestingController`). The real API is covered only by the Node characterization test, re-run unchanged (13 of 13).
- Mutation checks on the retry rules (add 400 as retryable, retry non-GET, change a delay) were all caught (`evidence/review/retry-mutation-checks.txt`).
- This file covers the automated evidence only. Kavin later ran the 12 manual browser scenarios himself; see `evidence/manual/README.md`. Those runs used the corrected order `[auth, error, retry]` and show real retry timing (500, 1000 and 2000 ms plus 15 to 32 ms overhead).
