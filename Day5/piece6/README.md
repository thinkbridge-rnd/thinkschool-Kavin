# Day 5 Piece 6: HTTP resilience with Polly

> **Status: implemented and tested locally. Not committed, not pushed, not deployed, no Azure resource touched.** All results are *local* (Release build); no GitHub CI run exists for this branch.

## 1. Objective

Add HTTP resilience with `Microsoft.Extensions.Http.Resilience` (Polly 8): a named `HttpClient`, `AddResilienceHandler`, at most 3 retries with exponential backoff and jitter, a circuit breaker (50% failure ratio, 30 s sampling), a 10 s total timeout, a structured log for every retry, and tests that force transient failures and prove the retries through real logs. Failures must never be swallowed.

## 2. The requirement, what the API actually calls, and how this piece interprets it

The assessment says:

> "If your API calls any other API (Entra ID for token validation, an external service), wrap the call in Polly."

The assessment does **not** say what to do when the API makes no such call, and it does **not** explicitly allow an isolated demonstration. What follows is my **interpretation**, and it may need **mentor confirmation**.

### 2.1 Inspection result

| Candidate | Finding |
|---|---|
| Application code | No `HttpClient`, `IHttpClientFactory` or `AddHttpClient` anywhere in `QuotesApi/`. |
| Internal JWT validation | Local: signature and lifetime are checked in-process. Not an HTTP call. |
| Entra ID metadata and JWKS | Fetched by the JwtBearer handler's own configuration manager (`options.Authority`). The application does not own that `HttpClient`; it has its own refresh and caching. The backchannel could in principle be given a resilient handler through JwtBearer's `BackchannelHttpHandler`, but that changes authentication internals, which this piece must not do without a supported, reviewed design. |
| Azure Monitor / Key Vault / Jaeger | SDK-owned exporters with their own retry. Not touched. |

**There is no application-owned outbound HTTP dependency, so the "wrap the call" condition has nothing to wrap today.** I did not invent an external service, an unused production client or an endpoint to satisfy the exercise.

### 2.2 What was built instead (interpretation)

A reusable `AddQuotesResilience()` on `IHttpClientBuilder` (`HttpResilienceExtensions.cs`). It is tested through a **controlled named `HttpClient`**: the tests register the client exactly as production code would, `services.AddHttpClient("test-client").AddQuotesResilience()`, and replace only the network with a scripted handler. That is the only way to force transient failures deterministically without calling a real service, and it exercises the real registered pipeline, not a copy of the retry logic.

### 2.3 Status in the running API (read this)

- **The resilience handler is not registered in the running API.** `Program.cs` does not call `AddQuotesResilience()`, and nothing in the application uses it.
- **It has not been exercised against production traffic**, nor any real network, nor the deployed container. Every result in this README comes from controlled tests.
- Production behaviour is unchanged by this piece.

### 2.4 Why the extension exists without a current consumer

It packages the assessed policy (order, limits, logging, safe-method rule) once, so it is reviewed and tested once. A future client then adopts it with one line and cannot get the order or the log content wrong. The cost is code that production does not call yet; that is accepted here because the alternatives were an invented dependency or a change to the Entra backchannel.

### 2.5 How a future real outbound dependency uses it

```csharp
services.AddHttpClient("payments", c => c.BaseAddress = new Uri("https://payments.example/"))
        .AddQuotesResilience();
```

Callers then take `IHttpClientFactory` (or a typed client) as usual. Rules for that client: do not add a second retry loop around it; do not add `AddStandardResilienceHandler` to the same client; decide per endpoint whether a non-GET call is safe to retry (it is not retried by default); read section 3.5 for what the caller must handle.

## 3. Implementation

Files: `QuotesApi/Extensions/HttpResilienceExtensions.cs` (new), `QuotesApi/Quotes.Tests.Unit/Http/` (new: `HttpResilienceTests.cs`, `ResilienceTestHarness.cs`), plus two package references (`evidence/05`).

### 3.1 Settings (actual constants from the source)

```csharp
    public const string PipelineName = "quotes-http-resilience";
    public const string LoggerCategory = "QuotesApi.HttpResilience";

    public static readonly TimeSpan TotalTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(3);

    public const int MaxRetryAttempts = 3;
    public static readonly TimeSpan InitialRetryDelay = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan MaxRetryDelay = TimeSpan.FromSeconds(5);

    // A Retry-After above this is not waited for: the response is returned to the
    // caller instead, so a server asking for a long pause cannot stall the budget.
    public static readonly TimeSpan MaxRetryAfter = TimeSpan.FromSeconds(5);

    public const double BreakerFailureRatio = 0.5;
    public static readonly TimeSpan BreakerSamplingDuration = TimeSpan.FromSeconds(30);

    // Default is 100 calls per window, which this API's traffic would never reach, so
    // the breaker would never act. 10 attempts in 30 s keeps a single unlucky request
    // (up to 4 attempts) from tripping it while still reacting to a real outage.
    public const int BreakerMinimumThroughput = 10;

    // Long enough for a struggling dependency to recover, short enough that the API
    // is not shut out of it for a whole minute after a blip.
    public static readonly TimeSpan BreakerBreakDuration = TimeSpan.FromSeconds(15);
```

### 3.2 Registration and resilience handler (actual source)

```csharp
public static class HttpResilienceExtensions
{
    public static IHttpClientBuilder AddQuotesResilience(this IHttpClientBuilder builder)
    {
        string clientName = builder.Name;

        builder.AddResilienceHandler(HttpResilience.PipelineName, (pipeline, context) =>
        {
            ILogger logger = context.ServiceProvider
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(HttpResilience.LoggerCategory);
            TimeProvider time = context.ServiceProvider.GetService<TimeProvider>() ?? TimeProvider.System;

            // Polly's own telemetry logs every attempt under the "Polly" category and puts
            // the exception MESSAGE in the line, which can carry a host or address. The
            // OnRetry log below is the single, message-free retry record, so Polly's
            // logger is turned off for this pipeline (metrics are a separate channel; not checked here).
            pipeline.ConfigureTelemetry(NullLoggerFactory.Instance);

            pipeline.AddTimeout(HttpResilience.TotalTimeout);

            pipeline.AddRetry(new HttpRetryStrategyOptions
            {
                MaxRetryAttempts = HttpResilience.MaxRetryAttempts,
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                Delay = HttpResilience.InitialRetryDelay,
                MaxDelay = HttpResilience.MaxRetryDelay,
                // The method comes from the pipeline context, not the response, because
                // an exception outcome has no response to read it from. No request
                // means no proof it is safe, so it is not retried.
                ShouldHandle = args => ValueTask.FromResult(
                    args.Context.GetRequestMessage() is { } request
                    && HttpResilience.IsRetryableMethod(request.Method)
                    && ShouldRetry(args.Outcome, time)),
                DelayGenerator = args => ValueTask.FromResult(args.Outcome.Result is { } r
                    ? HttpResilience.ReadRetryAfter(r, time.GetUtcNow())
                    : null),
                OnRetry = args =>
                {
                    // Safe fields only: no URL, headers, body or exception message.
                    logger.LogWarning(
                        "HTTP retry {Attempt} of {MaxAttempts} for client {ClientName} in {DelayMs} ms after {Failure}",
                        args.AttemptNumber + 1,
                        HttpResilience.MaxRetryAttempts,
                        clientName,
                        args.RetryDelay.TotalMilliseconds,
                        args.Outcome.Result is { } r
                            ? $"HTTP {(int)r.StatusCode}"
                            : args.Outcome.Exception?.GetType().Name);
                    return default;
                },
            });

            pipeline.AddCircuitBreaker(new HttpCircuitBreakerStrategyOptions
            {
                FailureRatio = HttpResilience.BreakerFailureRatio,
                SamplingDuration = HttpResilience.BreakerSamplingDuration,
                MinimumThroughput = HttpResilience.BreakerMinimumThroughput,
                BreakDuration = HttpResilience.BreakerBreakDuration,
                ShouldHandle = args => ValueTask.FromResult(HttpResilience.IsTransientFailure(args.Outcome)),
                OnOpened = args =>
                {
                    logger.LogError(
                        "HTTP circuit opened for client {ClientName} for {BreakSeconds} s",
                        clientName, args.BreakDuration.TotalSeconds);
                    return default;
                },
                OnClosed = _ =>
                {
                    logger.LogInformation("HTTP circuit closed for client {ClientName}", clientName);
                    return default;
                },
            });

            pipeline.AddTimeout(HttpResilience.AttemptTimeout);
        });

        return builder;
    }

    // A transient failure is retried unless the server asked for a pause longer than
    // the cap: then the response is surfaced instead of being waited out.
    private static bool ShouldRetry(Outcome<HttpResponseMessage> outcome, TimeProvider time)
    {
        if (!HttpResilience.IsTransientFailure(outcome)) return false;
        if (outcome.Result is { } response
            && HttpResilience.ReadRetryAfter(response, time.GetUtcNow()) is { } wait
            && wait > HttpResilience.MaxRetryAfter)
            return false;
        return true;
    }
}
```

### 3.3 Strategy order (outermost first)

| # | Strategy | Why here |
|---|---|---|
| 1 | Total timeout, 10 s | Outermost, so the budget covers retries **and** the backoff waits. Inside the retry it would restart for every attempt and the call could take minutes. |
| 2 | Retry, max 3, exponential, jitter | Re-runs everything below it. |
| 3 | Circuit breaker | **Inside** the retry: every attempt is counted, and once it opens the remaining retries fail fast instead of hammering a dead dependency. Outside the retry it would see only one result per call instead of one per attempt, so it would react much later. A test pins this: moving it outside fails 2 tests. |
| 4 | Attempt timeout, 3 s | Innermost: one hung attempt fails (and is retried, and counted by the breaker) instead of spending the whole 10 s. |

### 3.4 Behaviour decisions

- **Retried:** HTTP 408, 429, 500, 502, 503, 504, `HttpRequestException`, attempt timeouts. **Not retried:** other 4xx (400, 401, 403, 404 are answers, not faults), caller cancellation.
- **Only GET, HEAD and OPTIONS are retried.** A retried POST can create a second resource, and nothing here can prove an endpoint idempotent. PUT and DELETE are idempotent by the HTTP spec but are also left alone: safety is not established for any specific API.
- **Retry-After** (seconds or date) is used as the delay. If it is longer than 5 s the response is returned to the caller instead of being waited out, so a server cannot stall the 10 s budget.
- **Breaker numbers.** 50% over 30 s are the required values. `MinimumThroughput = 10` is my choice: the library default of 100 would never be reached by this API, so the breaker would never act. `BreakDuration = 15 s` is also my choice. Because the breaker is inside the retry, one call that fails completely adds 4 samples, so about 3 failing calls open it.
- **Never swallowed:** the final 5xx response is returned to the caller, and exceptions propagate (`HttpRequestException`, `TimeoutRejectedException` for the total timeout, `BrokenCircuitException` while open, `OperationCanceledException` on cancellation). Each is asserted in a test.

### 3.5 What the caller must handle (L1, L2, L3)

- **Final failures are the caller's to handle and log safely (L1).** The handler returns the last 5xx response or throws; it does not log the final failure itself beyond the retry lines. A caller that logs an exception must not log `Exception.Message` blindly: for network errors it can include a host or address. Log the exception type, the status code and a correlation id, and never the URL query, headers or body.
- **`Retry-After` can use up the remaining budget (L2).** A `Retry-After` of up to 5 s is honoured, but the 10 s total timeout still applies. If the server asks for more time than is left, the total timeout ends the wait and the caller receives `TimeoutRejectedException` instead of the 429 response. This follows from the strategy order; there is **no dedicated test** for that exact combination (tests cover `Retry-After` within the cap, beyond the cap, and the total timeout separately).
- **Timeouts throw `TimeoutRejectedException` (L3).** When the total timeout expires, Polly throws `Polly.Timeout.TimeoutRejectedException`, not `TaskCanceledException` or `TimeoutException`; callers must catch it by that type. It is asserted in `Send_AttemptsHang_TotalTimeoutBoundsTheWholeOperation`. Caller cancellation is different: it surfaces as `OperationCanceledException`.

## 4. Structured logging

Every retry writes one `Warning` through `ILogger` (category `QuotesApi.HttpResilience`) with named fields `Attempt`, `MaxAttempts`, `ClientName`, `DelayMs`, `Failure` (`HTTP 503` or an exception type). Circuit opened (`Error`) and closed (`Information`) are logged too. Not logged: URL, query string, headers, body, exception message.

A real finding while testing: Polly's own telemetry logs each attempt under category `Polly` **and writes the exception message into the line** (for example `Result: 'connection reset'`), which can carry a host or address, and it duplicates every retry. The pipeline therefore calls `ConfigureTelemetry(NullLoggerFactory.Instance)`, so the structured retry log above is the single record. Removing that line fails 2 tests (`evidence/04`). Whether Polly's metrics are still emitted was **not checked**.

.NET's own `System.Net.Http.HttpClient.*` logging is unchanged framework behaviour: it logs the request host and path (query and header values redacted by default). The secret test asserts that a token and a URL secret never appear in any log, and that nothing added here or by Polly carries the URL.

### Genuine retry logs (`evidence/01`)

Captured from the test run, handler script `503, 502, 200`:

```text
[Warning] QuotesApi.HttpResilience: HTTP retry 1 of 3 for client test-client in 364.0956 ms after HTTP 503
[Warning] QuotesApi.HttpResilience: HTTP retry 2 of 3 for client test-client in 997.0433 ms after HTTP 502
```

The jittered delays are random, so a rerun prints different numbers. Over 100 independent runs the mean delays were 442, 571 and 1,039 ms for retry 1, 2 and 3 (growth on average; a single run is not strictly increasing, because Polly's jitter is decorrelated).

## 5. Tests

29 tests in `Quotes.Tests.Unit/Http/`. They register the **real** pipeline (`AddHttpClient` + `AddQuotesResilience`) and replace only the network with a scripted handler. Time is virtual (`FakeTimeProvider`), so 10 s budgets and 15 s break durations cost no wall-clock time; the whole class runs in about 2 s. The logger is a capturing provider, so assertions read the real log entries.

| Requirement | Test(s) |
|---|---|
| 1. Immediate success, no retry | `Send_ImmediateSuccess_MakesOneAttemptAndLogsNoRetry` |
| 2. Transient failures then success | `Send_TransientFailuresThenSuccess_RetriesAndLogsEachRetry`, `Send_OtherTransientStatuses_AreRetried` (408, 429, 500, 504) |
| 3. Exhaustion and final failure | `Send_RetriesExhausted_ReturnsTheFinalFailureResponse` (4 calls, 503 returned), `Send_NetworkExceptionsExhausted_PropagatesTheException` |
| 4. Structured retry logs | the transient test (fields `Attempt`, `MaxAttempts`, `ClientName`, `DelayMs`, `Failure`), `Send_RetryLogs_NeverContainUrlSecretsOrHeaders` |
| 5. Permanent errors not retried | `Send_PermanentClientError_IsNotRetried` (400, 401, 403, 404) |
| 6. Caller cancellation | `Send_CallerCancelsDuringBackoff_StopsWithoutFurtherAttempts` |
| 7. Total timeout | `Send_AttemptsHang_TotalTimeoutBoundsTheWholeOperation` (also proves an attempt timeout is retried: with the 3 s attempt timeout removed it fails, because only one call is made; elapsed virtual time at least 10 s and under 11 s, where the upper bound leaves room for 250 ms virtual steps and a slow CI machine and still fails if the budget is lost) |
| 8. Breaker opens at threshold | `Send_ConsecutiveFailures_OpensCircuit...` (opens at exactly 10 attempts), `Send_FailureRatio_DecidesWhetherTheCircuitOpens` (40% stays closed, 50% opens), `Send_FailuresOlderThanSamplingDuration_AreNotCounted` |
| 9. Open circuit blocks requests | same test: handler call count unchanged while open; `Send_AfterBreakDuration_TrialRequestClosesTheCircuitOnSuccess` |
| 10. Non-idempotent not retried | `Send_NonSafeMethodFails_IsNotRetried` (POST, PUT, PATCH, DELETE), `Send_NonSafeMethodThrows_IsNotRetried` |
| Also | jitter and growth, `Retry-After` within and beyond the cap, `Settings_MatchTheAssessmentRequirements` (literal 3, 0.5, 30 s, 10 s) |

### Actual transient-failure test (from the source)

```csharp
    [Fact]
    public async Task Send_TransientFailuresThenSuccess_RetriesAndLogsEachRetry()
    {
        var handler = ScriptedHandler.Statuses(
            HttpStatusCode.ServiceUnavailable, HttpStatusCode.BadGateway, HttpStatusCode.OK);
        using var h = new ResilienceTestHarness(handler);

        var response = await h.RunAsync(() => h.CreateClient().SendAsync(Get(), Ct));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        handler.Calls.Should().Be(3);
        var logs = h.RetryLogs;
        logs.Should().HaveCount(2);
        logs.Should().OnlyContain(l => l.Level == LogLevel.Warning);

        // Structured fields, not just text: they are what a log query filters on.
        logs[0].State["Attempt"].Should().Be(1);
        logs[1].State["Attempt"].Should().Be(2);
        logs.Should().OnlyContain(l => (int)l.State["MaxAttempts"]! == 3);
        logs.Should().OnlyContain(l => (string)l.State["ClientName"]! == ResilienceTestHarness.ClientName);
        logs[0].State["Failure"].Should().Be("HTTP 503");
        logs[1].State["Failure"].Should().Be("HTTP 502");
        logs.Should().OnlyContain(l =>
            (double)l.State["DelayMs"]! > 0 && (double)l.State["DelayMs"]! <= 5000);

        // Visible in the test output so the real log lines can be captured as evidence.
        foreach (var entry in h.Logs.Entries.Where(e => e.Category == HttpResilience.LoggerCategory))
            TestContext.Current.TestOutputHelper?.WriteLine($"[{entry.Level}] {entry.Category}: {entry.Message}");
    }
```

### Actual circuit-breaker test (from the source)

```csharp
    [Fact]
    public async Task Send_ConsecutiveFailures_OpensCircuitAtMinimumThroughputAndStopsSendingRequests()
    {
        var handler = ScriptedHandler.Statuses(HttpStatusCode.ServiceUnavailable);
        using var h = new ResilienceTestHarness(handler);
        var client = h.CreateClient();

        int calls = 0;
        BrokenCircuitException? broken = null;
        while (broken is null && calls < 10)
        {
            calls++;
            try { await h.RunAsync(() => client.SendAsync(Get(), Ct)); }
            catch (BrokenCircuitException ex) { broken = ex; }
        }

        broken.Should().NotBeNull("the circuit must open once enough attempts have failed");
        handler.Calls.Should().Be(10);
        h.Logs.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.StartsWith("HTTP circuit opened"));

        // While open, new calls fail fast and nothing reaches the dependency.
        int before = handler.Calls;
        var act = () => h.RunAsync(() => client.SendAsync(Get(), Ct));
        await act.Should().ThrowAsync<BrokenCircuitException>();
        handler.Calls.Should().Be(before);
    }
```

### Results (local, Release; `evidence/02`, `03`)

- Build: 0 warnings, 0 errors.
- Full suite: **720 passed, 0 failed** (29 domain, 255 unit, 417 integration, 19 SQL Server). Baseline 691, so +29, all in the unit project (226 to 255). The baseline was derived (720 minus 29), not re-run on a clean main.
- The final 29 resilience tests passed 20 runs in a row with no rebuild between them (20 of 20). An earlier 27-test version also passed 15 of 15.
- Targeted mutation checks: 13 of 13 deliberate breakages caught (`evidence/04`). They found two weaknesses in my own first version of the tests (tests that compared a value with itself, and a jitter assertion that was flaky by design); both were fixed.
- No vulnerable packages reported for the solution (`evidence/03`).

Verification commands (mirror CI):

```bash
dotnet build QuotesApi.slnx -c Release --no-incremental
dotnet test QuotesApi.slnx -c Release --no-build --blame-hang-timeout 5m --blame-hang-dump-type none
dotnet test QuotesApi/Quotes.Tests.Unit/Quotes.Tests.Unit.csproj -c Release --no-build \
  --filter "FullyQualifiedName~HttpResilienceTests" --logger "console;verbosity=detailed"
```

## 6. Architecture decisions

- **`AddResilienceHandler`, not the Standard handler.** The assessment fixes specific values and an order; stating them explicitly is clearer than overriding defaults.
- **Own `OnRetry` log** instead of relying on Polly's telemetry (section 4).
- **Reusable extension, not wired into `Program.cs`** (section 2): no behaviour change, no invented dependency.
- **`TimeProvider` from DI** drives the pipeline, which is what lets the tests use virtual time. The extension resolves it with a fallback to `TimeProvider.System`.
- **Dependencies:** `Microsoft.Extensions.Http.Resilience` 10.11.1 (MIT) brings `Polly.Core` 8.4.2 (BSD-3-Clause); `Microsoft.Extensions.TimeProvider.Testing` 10.11.1 (MIT, tests only). Versions were verified on nuget.org and licences read from the packages (`evidence/05`).

## 7. Security considerations

- Logs carry only attempt, delay, status code or exception type, and the client name. A test sends a URL secret and a bearer token and asserts neither appears anywhere.
- No `Authorization` handling is added; 401 and 403 are returned immediately, never retried.
- Retry is limited to safe methods; non-idempotent calls cannot be duplicated.
- The 10 s budget and the 5 s `Retry-After` cap stop a hostile or broken dependency from holding requests open.
- No credentials, configuration or Azure change. `Program.cs`, authentication and the database are untouched.

## 8. Known limitations

- **Not registered in the running API and not exercised against production traffic (section 2.3).** The effect in production is none until a real client adopts it. Whether the assessment accepts this interpretation is a question for the mentor.
- **Optional recovery test deferred (T1).** No test covers a *failed* trial request after the break duration (the circuit re-opening). The successful recovery path is tested; the failed-trial path is Polly's own behaviour and is not covered here.
- **Breaker state is per named pipeline.** Whether that state survives `HttpClient` handler rotation was not tested (UNVERIFIED).
- **A 429 or 5xx counts as a breaker failure**, and so does a POST failure even though POST is not retried. A dependency that rate-limits will open the circuit; that is a policy choice to revisit per dependency.
- **`MinimumThroughput` (10) and `BreakDuration` (15 s) are judgement values**, not measured.
- Only GET, HEAD and OPTIONS are retried; an idempotent PUT or DELETE needs a per-client decision.
- Polly metrics after silencing its logger were not checked.
- Virtual time proves the logic, not real timer behaviour; no real-network failure was exercised (by design: no real external service was called).
- Jitter randomness is tested statistically (100 samples, 1.2x margin against an observed 2x); it is not formally deterministic.

## 9. What would break this

- Moving the breaker outside the retry (tests fail), or the total timeout inside it.
- Replacing `AddResilienceHandler` with the Standard handler on the same client: two retry layers.
- A caller adding its own retry loop around a resilient client.
- Raising `MaxRetryAttempts` without raising `TotalTimeout`: the budget cuts the retries short.
- Sending a non-idempotent request with an endpoint-specific idempotency key and expecting a retry: it will not be retried.

## 10. Evidence index (`evidence/`)

| File | Content |
|---|---|
| 01 | Genuine retry logs from the test run |
| 02 | All 29 resilience test results |
| 03 | Final Release build, full suite, stability, vulnerability check |
| 04 | Mutation checks |
| 05 | Packages, versions, licences |
| 06 | Secret scan |
| 07 | Screenshot of a real run of the resilience tests (`07-polly-retry-test-result.png`): 29 of 29 passed, with two retry log lines (328.564 ms after HTTP 503, 390.3584 ms after HTTP 502). Delays are random, so they differ from the ones quoted in section 4; both are genuine |
