# Day 22 / Piece 1: Resilience with Polly (bulkhead added to the existing pipeline)

## Objective

An outbound-dependency resilience pipeline with retry (exponential backoff, idempotent
methods only), circuit breaker, timeout and bulkhead, plus proof that the breaker opens under
sustained failure and recovers through Half-Open.

## What already existed and what this piece added

Inspection of the repo (branch `day21-piece1-hybridcache`, .NET 10, `net10.0`) showed that
retry, circuit breaker and timeout were built on Day 5 (`HttpResilienceExtensions.cs`, with
lifecycle tests). **Those were preserved unchanged.** The gap was the bulkhead.

| Requirement | Status | Where |
|---|---|---|
| Retry, exponential backoff + jitter, GET/HEAD/OPTIONS only | existing (Day 5) | `AddRetry`, `IsRetryableMethod` |
| Circuit breaker | existing (Day 5) | `AddCircuitBreaker` |
| Timeout (total + per attempt) | existing (Day 5) | two `AddTimeout` |
| **Bulkhead / concurrency limit** | **added (Day 22)** | `AddRateLimiter` + `ConcurrencyLimiterOptions` |
| Bulkhead config + startup validation | **added** | `HttpResilienceOptions`, `appsettings.json` |
| Tests + real log evidence for the bulkhead | **added** | `BulkheadTests`, `ResilienceEvidenceTests` |

Versions: `Microsoft.Extensions.Http.Resilience` 10.11.1, Polly.Core / Polly.RateLimiting 8.4.2
(transitive). **No new packages.**

The one real outbound dependency is Entra ID's OpenID metadata/JWKS fetch, reached through the
named client `entra-metadata`. Any other client opts in with `AddHttpClient("x").AddQuotesResilience()`.

## Pipeline order (outermost first)

```
total timeout (10 s)  ->  bulkhead (10 slots, queue 0)  ->  retry (3, exp. backoff + jitter)
   ->  circuit breaker (50% over 30 s, min 10, break 15 s)  ->  attempt timeout (3 s)  ->  network
```

Why the bulkhead sits there:

- **Outside retry and breaker** so a rejection never reaches either. It is not retried (a retry
  would add load to a saturated client) and not counted as a dependency failure. Proven by
  `Send_RejectedCalls_AreNeitherRetriedNorCountedByTheCircuitBreaker`.
- **Inside the total timeout** so the overall budget still bounds everything.
- **One slot per call, held across its retries and backoff waits.** Deliberate: a call that is
  retrying is still using the dependency. Pinned by `Send_CallWaitingOutARetryBackoff_StillHoldsItsPermit`.
- A rejection is thrown as `RateLimiterRejectedException` and is **not swallowed**; the caller sees it.

## Configuration

```json
"HttpResilience": { "BulkheadPermitLimit": 10, "BulkheadQueueLimit": 0, ... }
```

Env vars: `HttpResilience__BulkheadPermitLimit`, `HttpResilience__BulkheadQueueLimit`. Validated at
startup (`PermitLimit >= 1`, `QueueLimit >= 0`); invalid values stop the app before it serves traffic.

Reasoning for 10 / 0 (a starting point, **not measured**):

- **10 permits:** this API's only outbound HTTP dependency is the Entra metadata/JWKS refresh, which
  is rare and low-concurrency. 10 is generous for that, yet a hard ceiling on sockets and memory if a
  dependency stalls and calls start piling up.
- **Queue 0:** a queue only adds latency to calls that are already slow. Failing fast gives the
  caller an immediate, actionable error and frees the request. Raise it only with a measured need.

## Actual test evidence (local runs, then GitHub CI)

Commands (from repo root):

```bash
dotnet build QuotesApi.slnx --configuration Release
dotnet test QuotesApi.slnx --configuration Release --no-build --blame-hang-timeout 5m --blame-hang-dump-type none
dotnet test QuotesApi/Quotes.Tests.Unit/Quotes.Tests.Unit.csproj -c Release --filter "FullyQualifiedName~ResilienceEvidenceTests" --logger "console;verbosity=detailed"
```

Release build: succeeded, 0 warnings, 0 errors. Final CI-equivalent run (restore, Release build,
`dotnet test QuotesApi.slnx`, Docker running), all **local**:

| Project | Result |
|---|---|
| `Tests.Domain` | 29 passed |
| `Quotes.Tests.Unit` | 503 passed (15 s) |
| `Quotes.Tests.Integration` | 593 passed (1 m 8 s) |
| `Quotes.Tests.SqlServer` | 55 passed (1 m 18 s, real SQL Server container) |
| **Total** | **1180 passed, 0 failed** |

An earlier solution-level run on the same code had 2 integration failures, and the SQL Server
tests could not run because Docker was stopped; see "Test stability" below.

Unit tests added: 8 in `BulkheadTests`, 4 in `ResilienceEvidenceTests`, 3 new option-validation
theory cases, plus bulkhead assertions added to the two existing defaults/binding tests. Unit total
before = 503 - 15 = 488 (derived, not re-run on the old commit).

### GitHub CI for commit `7991d37`

Two workflow runs exist for `7991d37103072093e86b486c3098f4def55285dc`. Both succeeded. The figures
below were read from the downloaded run logs.

| Run | Trigger | Result |
|---|---|---|
| [53100729656](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/53100729656) | push | success |
| [53101142585](https://github.com/thinkbridge-rnd/thinkschool-Kavin/actions/runs/53101142585) | pull_request | success |

Each run's log reports the same test totals:

| Project | Passed | Failed | Skipped |
|---|---|---|---|
| `Quotes.Tests.Unit` | 503 | 0 | 0 |
| `Tests.Domain` | 29 | 0 | 0 |
| `Quotes.Tests.Integration` | 593 | 0 | 0 |
| `Quotes.Tests.SqlServer` (Testcontainers, SQL Server 2022) | 55 | 0 | 0 |
| **Total** | **1180** | **0** | **0** |

This equals the local total of 1180. **Coverage gate:** both runs report `QuotesApi line coverage:
97.16% (5852 of 6023 lines); minimum 70%`, which passes.

Limits of this evidence: the CI logs print per-project totals, not per-test names, so they do not
show `BulkheadTests` or `ResilienceEvidenceTests` executing individually. That the new unit tests ran
is inferred from the unit total (503 = 488 + 15); the individual results are in the local output under
`evidence/`. These CI results are for `7991d37`; a later documentation-only commit on this branch
(this README update) triggers its own runs, whose result is not recorded here.

Pull request: [#74](https://github.com/thinkbridge-rnd/thinkschool-Kavin/pull/74), targeting
`day21-piece1-hybridcache` so that it shows only the Day 22 change.

Requirement-to-test map:

| Required scenario | Test |
|---|---|
| Concurrency limit | `Send_MoreConcurrentCallsThanPermits_OnlyThePermitLimitReachesTheDependency` (25 calls: 10 reach the dependency, 15 rejected) |
| Immediate rejection | `Send_CapacityExhausted_RejectsImmediatelyWithoutWaiting` |
| Permit released after success / failure / cancellation / timeout | `Send_AfterACall{Completes,Fails,IsCancelled,TimesOut}_ItsPermitIsReleased` |
| Rejections not counted by the breaker, not retried | `Send_RejectedCalls_AreNeitherRetriedNorCountedByTheCircuitBreaker` |
| Closed -> Open -> Half-Open -> Closed | `CircuitBreakerLifecycleTests` (8, existing), `ResilienceEvidenceTests.CircuitBreaker_...` |
| Retry + backoff, timeouts | `HttpResilienceTests` (existing), `ResilienceEvidenceTests` |

Targeted mutation check (partial evidence only): the bulkhead was moved **inside** the circuit
breaker in a scratch copy. The bulkhead test class did **not complete**: 3 of its 8 tests passed,
then the run made no progress for 90 s and was aborted (an earlier attempt also failed to finish
within 400 s). The hang output does not say which test hung or why, so it is **not** shown here
that rejected calls were being retried; that is only a likely explanation. What this supports is
that the bulkhead tests are sensitive to the strategy order. It is not a precise proof of which
guarantee caught it, and the experiment was not repeated. The scratch copy was deleted; the
repository pipeline file is byte-identical to its pre-experiment state.

### Real log output

Copied from `evidence/evidence-tests-output.txt`. These logs come from **virtual-time tests**:
`ResilienceEvidenceTests` runs the real pipeline, but over a scripted in-process handler and a
`FakeTimeProvider`, so "15 s" costs no wall-clock time and no network is involved. Log lines appear
under the step that produced them.

**Real-network tests are separate and their output is not in this folder.** The existing
`RealNetworkResilienceTests` (Day 5) run the same pipeline in real time over a loopback Kestrel/TLS/TCP
server, including `PersistentFailure_FinalResponseReturned_CircuitOpens_ThenRejectsWithoutContactingTheServer`,
`OpenCircuit_AfterTheBreakDurationAndRecovery_HalfOpensAndCloses`,
`SlowResponse_AttemptTimeoutFires_AndTheRetrySucceeds` and
`EveryAttemptHangs_TotalTimeoutEndsTheWholeOperation_AndTheFailureIsNotSwallowed`. They use shortened
settings (for example an 800 ms break) and are part of the 593 passing integration tests, but this
piece did not capture their log output, and there is no real-network test for the bulkhead.

**Circuit breaker: Closed -> Open -> Half-Open -> Closed**

```
[00:00:00.000] -- CLOSED: healthy dependency, call returns 200
[00:00:00.000] -- failing call 1 of 3 returns 503 (dependency contacted: 2 times)
[00:00:00.000] -- failing call 2 of 3 returns 503 (dependency contacted: 3 times)
[00:00:00.000] -- failing call 3 of 3 returns 503 (dependency contacted: 4 times)
               log> Error       HTTP circuit opened for client test-client for 15 s
[00:00:00.000] -- OPEN: call rejected with BrokenCircuitException, dependency contacted: 4 times
[00:00:00.000] -- OPEN: call rejected with BrokenCircuitException, dependency contacted: 4 times
[00:00:00.000] -- OPEN: call rejected with BrokenCircuitException, dependency contacted: 4 times
[00:00:15.001] -- break duration elapsed; dependency has recovered
[00:00:15.001] -- trial call returns 200
               log> Warning     HTTP circuit half-open for client test-client: sending a trial request
               log> Information HTTP circuit closed for client test-client
[00:00:15.001] -- CLOSED again: normal traffic resumes
```

(Test harness uses `BreakerMinimumThroughput = 4`; the production default is 10.) While open,
the dependency count stays at 4: rejected calls never reach it.

**Retry with exponential backoff and jitter** (delays are the real random jitter values from the captured run and change on every run;
they are not guaranteed to increase one by one. Growth on average is asserted by the
existing `Send_ThreeRetries_UsesJitteredDelaysThatGrowOnAverage`)

```
-- GET returned 200 after 3 attempts
   log> Warning     HTTP retry 1 of 3 for client test-client in 57.5626 ms after HTTP 503
   log> Warning     HTTP retry 2 of 3 for client test-client in 805.3934 ms after HTTP 503
```

**Timeout** (hanging dependency)

```
-- GET failed with TimeoutRejectedException after 3 attempts
   log> Warning     HTTP attempt timeout of 3000 ms reached for client test-client
   log> Warning     HTTP retry 1 of 3 for client test-client in 576.2812 ms after TimeoutRejectedException
   log> Warning     HTTP attempt timeout of 3000 ms reached for client test-client
   log> Warning     HTTP retry 2 of 3 for client test-client in 511.1175 ms after TimeoutRejectedException
   log> Error       HTTP total timeout of 10000 ms reached for client test-client
```

**Bulkhead rejection** (3 permits in this scenario)

```
-- 3 of 3 slots in use, dependency contacted: 3 times
-- extra call 1 rejected immediately with RateLimiterRejectedException, dependency contacted: 3 times
   log> Warning     HTTP bulkhead rejected a call for client test-client: 3 concurrent calls already in flight
-- extra call 2 rejected immediately with RateLimiterRejectedException, dependency contacted: 3 times
   log> Warning     HTTP bulkhead rejected a call for client test-client: 3 concurrent calls already in flight
-- in-flight calls completed, slots released
-- a new call is accepted again
```

## Before / after behaviour

- **Before:** the `entra-metadata` client had retry, breaker and timeouts but **no cap on concurrent
  calls**; a stalled dependency could accumulate in-flight calls up to the total-timeout budget.
- **After:** at most 10 calls are in flight per client; further calls fail immediately with
  `RateLimiterRejectedException` and a warning log, leaving the breaker's statistics untouched.
- The "before" behaviour is by construction (no limiter existed). I did **not** load-test the old
  code, so no before/after numbers or latency improvements are claimed.

## Test stability (investigated)

- **`RealNetworkResilienceTests.CallerCancellation_StopsTheRealRequest_WithoutRetryOrCircuitFailure`**
  is timing-fragile and **pre-existing**. It cancels 150 ms after starting a GET over a fresh
  loopback TCP+TLS connection. On a cold connection the handshake can take longer than that: in a
  diagnostic run the call was cancelled at about 175 ms with **0 requests at the server**, so the
  assertion `server saw 1 request` failed. Evidence: it failed 3 of 3 in isolation on an untouched
  checkout of the previous commit (`a22d95f`); with a warm-up GET added before the cancel (scratch
  copy only, not in the repo) it passed 5 of 5. It also passed in all 3 integration-only
  runs and in the final solution run. It is not caused by the bulkhead. The repo test was not changed.
- **`CorrelatedLoggingTests.AddCollectionItem_InDevelopment_EveryEventOfTheRequestSharesOneTraceId`**
  failed once, in the first solution-level run (test hosts of several projects ran in parallel).
  That run's error message was not kept, so the **cause is unproven**. It passed 10 of 10 in
  isolation, in 3 of 3 integration-only runs and in the final solution run. Treat it as an
  unexplained, load-dependent flake unrelated to HTTP resilience.
- GitHub CI for `7991d37` passed (see "GitHub CI for commit `7991d37`" above).

## Limitations and failure scenarios

- The limiter belongs to the handler chain, which `IHttpClientFactory` rotates every
  `HandlerLifetime` (2 min), so the in-flight count resets at rotation.
- The permit is released when `SendAsync` returns. A caller using `ResponseHeadersRead` and still
  streaming the body is no longer counted.
- A rejected call surfaces as an exception. For the Entra metadata refresh, a rejection should only
  fail that one refresh; how `ConfigurationManager` behaves then was not tested here.
- The 10 / 0 values are a reasoned starting point, not tuned from traffic measurements.
- Tests use a scripted handler and virtual time; only the existing `RealNetworkResilienceTests` use
  a real loopback socket.
- Retries are limited to GET/HEAD/OPTIONS; a POST is never retried (no idempotency keys exist).

## Key source files

- `QuotesApi/Extensions/HttpResilienceExtensions.cs` (pipeline and ordering)
- `QuotesApi/Services/HttpResilienceOptions.cs` (options and validation)
- `QuotesApi/appsettings.json`
- `QuotesApi/Quotes.Tests.Unit/Http/BulkheadTests.cs`, `ResilienceEvidenceTests.cs`, `HttpResilienceOptionsTests.cs`
- `Day22/piece1/evidence/` (raw captured output)

## What would break this

- Moving the bulkhead inside the retry or breaker (rejections would be retried or counted).
- A new long-lived client that reuses the pipeline with a much higher natural concurrency and the default 10.
- Setting `QueueLimit` high without a timeout: callers would wait behind a stalled dependency.
