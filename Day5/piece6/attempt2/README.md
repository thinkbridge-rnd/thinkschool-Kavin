# Day 5 Piece 6, Attempt 2: Polly resilience wired into the running Quotes API

> **Status: implemented and verified locally (Release). Not committed, not pushed, no GitHub CI run exists yet, no Azure resource touched.** Every result below is labelled *local*. The original Piece 6 files and evidence are preserved; Attempt 2 adds to them.

## 1. Mentor findings and where each is addressed

| Mentor finding | Status | Implementation | Evidence |
|---|---|---|---|
| Not integrated with the running API; Entra metadata not covered | **PASS (local)** | `EntraMetadataHttpClient.cs` registers the named client `entra-metadata` with `AddQuotesResilience()`; `EntraIdAuthenticationExtensions.cs` sets `JwtBearerOptions.BackchannelHttpHandler` to a handler that resolves that client's chain. Registered in `Program.cs` via `AddQuotesHttpResilience`. | `EntraMetadataResilienceTests` (10 tests, real app + real HTTPS), `13-...output.txt`, mutation M1 |
| Hardcoded configuration values | **PASS** | `HttpResilienceOptions` bound from `appsettings.json` `HttpResilience` section; env override `HttpResilience__*`; `IValidateOptions` + `ValidateOnStart` | `HttpResilienceOptionsTests` (26), `ResilienceHostConfigurationTests` (6), mutations M4, M5, M6 |
| Circuit reopening unverified | **PASS** | full lifecycle in virtual time, plus real-network recovery | `CircuitBreakerLifecycleTests` (8), `RealNetworkResilienceTests`, `EntraMetadataResilienceTests` outage test |
| Handler rotation unverified | **PASS** (with documented behaviour, section 4) | measured on the real `IHttpClientFactory` and through the real JwtBearer backchannel | `HandlerRotationTests` (5), `EntraBackchannel_After...` test, mutation M2 |
| Telemetry unverified | **PASS** (logs, metrics, traces captured) | `.WithMetrics(AddMeter("Polly"))`; new log events | `ResilienceTelemetryTests` (4), `13-...output.txt` |
| No real-network testing | **PASS (local)** | Kestrel HTTPS loopback server on an ephemeral port | `LoopbackServer.cs`, `RealNetworkResilienceTests` (9) |
| No GitHub CI execution | **OPEN** | New tests live in the existing projects, so CI discovers them with no workflow change (section 7). Needs your approval to push. | none yet; **not claimed** |

## 2. Runtime architecture

```
request -> JwtBearer("EntraId") -> ConfigurationManager (cache, refresh, key rotation: unchanged)
              -> HttpDocumentRetriever -> HttpClient(BackchannelHttpHandler)
                    = FactoryChainHandler  --per request-->  IHttpMessageHandlerFactory.CreateHandler("entra-metadata")
                          -> ResilienceHandler: total timeout -> retry -> circuit breaker -> attempt timeout
                          -> primary handler (real sockets, TLS validation on)
```

**Why not just register a named client?** JwtBearer builds one `HttpClient` per scheme from `BackchannelHttpHandler` and keeps it for the process life; a named client registration changes nothing there (verified by the tests: without M1's wiring the retry/circuit tests fail, 9 of 9 Entra tests). Two supported options were rejected:

- `options.Backchannel = factory.CreateClient(...)`: a singleton holding one chain forever, so the factory never rotates it and DNS changes are never seen.
- A hand-built `SocketsHttpHandler` with `PooledConnectionLifetime`: works, but duplicates the pipeline instead of reusing the registered one.

Chosen: a thin handler that asks `IHttpMessageHandlerFactory` for the named client's chain on every metadata request. The factory returns the cached chain until `HandlerLifetime` (default 2 min, configurable) expires, then a new one, so DNS/connection rotation works and JwtBearer keeps its own timeout, user-agent and size limit. Cost: one dictionary lookup per metadata request (metadata is cached for hours, so this is rare).

Preserved and re-tested over the network: issuer, audience and signature validation (wrong key, wrong audience, wrong issuer, garbage token are all 401), metadata caching (2 requests for 2 sign-ins), signing-key rotation (unknown `kid` refreshes through the pipeline), `RequireHttpsMetadata = true`, no credentials sent to the IdP (`HadAuthorizationHeader` is false for every metadata request). No certificate validation was disabled in the product code.

**Metadata outage fails closed:** with the circuit open or the dependency down, a sign-in returns **401** (observed), never a bypass. The existing `ExceptionMiddleware` and 401 handling are untouched.

## 3. Configuration (`HttpResilience` section)

| Setting | Default | Setting | Default |
|---|---|---|---|
| `MaxRetryAttempts` | 3 (valid 1 to 10) | `BreakerFailureRatio` | 0.5 (0 < r <= 1) |
| `InitialRetryDelay` | 00:00:00.500 | `BreakerSamplingDuration` | 00:00:30 (>= 500 ms) |
| `MaxRetryDelay` | 00:00:05 (>= initial) | `BreakerMinimumThroughput` | 10 (>= 2) |
| `UseJitter` | true | `BreakerBreakDuration` | 00:00:15 (>= 500 ms) |
| `MaxRetryAfter` | 00:00:05 (>= 0) | `TotalTimeout` | 00:00:10 |
| `HandlerLifetime` | 00:02:00 (>= 1 s) | `AttemptTimeout` | 00:00:03 (must be < `TotalTimeout`) |

Exponential backoff and the order total timeout -> retry -> breaker -> attempt timeout are fixed in code. Example override: `HttpResilience__AttemptTimeout=00:00:05`. Invalid values stop startup with a message naming the setting (tested at unit level and through the real host: ratio 1.5, negative total timeout, attempt >= total, 0 retries). `MaxRetryAttempts = 0` is rejected because Polly itself rejects it (found when a test used 0). Only GET/HEAD/OPTIONS are retried; a POST failure is returned, not retried (`PostFailure_IsNotRetried...` over real TCP).

## 4. Handler rotation and circuit state (measured, not assumed)

On the real factory with a 1 s lifetime (`HandlerRotationTests`):

| Question | Measured result |
|---|---|
| Reuse within lifetime | 20 clients -> 1 handler chain |
| After expiry | a new chain is built on the next resolve |
| Existing client after rotation | keeps working on its **old** chain; old chain **not** disposed while referenced |
| New client | uses the new chain |
| **Circuit state across rotation** | **survives**: the breaker belongs to the named pipeline, not the chain. A new chain still rejects (`BrokenCircuitException`) with 0 requests to the dependency |
| Caller cancellation on a rotated chain | `OperationCanceledException`; 4 cancelled calls did not trip the circuit |
| Disposal | an expired, unreferenced chain **is** disposed by the factory (its 10 s cleanup timer + GC; test waits with a 40 s bound, about 11 s in practice). **Disposing the DI container did not dispose the active chain** (a Dispose-on-container test failed; recorded as framework behaviour, not asserted) |
| Entra path | `EntraBackchannel_AfterTheHandlerLifetime_...`: chain #1 carried only the first download (2 requests); after expiry the key-rotation refresh went through chain #2. Mutation M2 (cache one chain) fails it |

## 5. Circuit breaker results (all local)

Virtual time (`FakeTimeProvider`, `CircuitBreakerLifecycleTests`): closed under 50 successes; opens exactly at the minimum throughput and the failing response is still returned; 5 further calls throw `BrokenCircuitException` with the dependency call count unchanged; still open 1 ms before the break duration; half-open trial reaches the dependency exactly once; successful trial closes (and failures are counted from zero again); **failed trial re-opens** (`opened` logged twice) and rejects for a full new break duration; second trial after recovery closes. Scope: two clients from one name **share** a breaker; two different named clients are **isolated**.

Real network (`RealNetworkResilienceTests`, `EntraMetadataResilienceTests`): 503/502 then 200 retried; hung attempt times out and is retried; every attempt hanging ends at the total timeout (`TimeoutRejectedException`, 0.9 to 1.5 s for a 1 s budget; this bound is what catches M8); persistent 503 returns the final 503, opens after 4 attempts, then 3 calls make **0** further requests; after `Heal()` the breaker half-opens, closes, and traffic resumes; Entra outage -> 401, circuit open -> dependency not contacted, recovery -> sign-in works again.

## 6. Telemetry (captured from the running app)

- **Logs** (Serilog sink of the real host, category `QuotesApi.HttpResilience`): retry (client, attempt, max, delay, `HTTP 503` or exception type), circuit opened / **half-open (new)** / closed, attempt and total timeout (new). Example, `13-...output.txt`:
  `HTTP retry 1 of 3 for client "entra-metadata" in 26.3059 ms after "HTTP 503"`. Test asserts exactly one retry record per retry (Polly's own logger stays silenced), and that the access token, `Bearer`, host and URL never appear in the resilience messages or any log text.
- **Metrics:** `WithMetrics(AddMeter("Polly"))` added to the existing OpenTelemetry setup (the Azure Monitor distro attaches its exporter to the same provider). A reader on the **app's real MeterProvider** exported `resilience.polly.strategy.events`: `Retry|OnRetry`, `CircuitBreaker|OnCircuitOpened`, `PipelineExecuting`. Counts are exact only for a uniquely named probe client, because **Polly's meter is process-wide**: my first version failed 1 in 12 parallel runs for that reason (`12a-...`); the app's own `entra-metadata` pipeline is checked for presence only.
- **Traces:** one client span per attempt on the app's TracerProvider (503, 503, 200 for discovery, then 200 for keys), no header values in tags. Existing `AddHttpClientInstrumentation` was enough; nothing duplicated.
- **Known:** .NET's `HttpClient` logging scope adds `Uri` (scheme, host, path; no query for these endpoints) to Serilog events written inside the call, including ours. It is framework behaviour, public metadata URL only.
- Not verified: exporting to Azure Monitor/App Insights (no Azure access used).

## 7. Tests, counts and CI

| Project | Baseline (this branch point) | Final | Added |
|---|---|---|---|
| Tests.Domain | 29 | 29 | 0 |
| Quotes.Tests.Unit | 306 | **345** | +39 (options 26, circuit 8, rotation 5; `Unit.Http` now 68 tests) |
| Quotes.Tests.Integration | 448 | **477** | +29 (Entra 10, real network 9, telemetry 4, host config 6) |
| Quotes.Tests.SqlServer | 28 (failed: Docker was off; passed once started) | 28 | 0 |
| **Total** | 811 (29+306+448+28, SQL Server not run in the baseline) | **879, 0 failed, 0 skipped** | +68 |

(Local, Release: `11-full-regression-tests.txt`, build 0 warnings 0 errors.) The baseline file `00-baseline-before-changes.txt` records unit 306, integration 448 and the 28 SQL Server failures caused by Docker being off.

**CI:** `.github/workflows/ci.yml` runs the unit, domain and integration projects and the SQL Server project, so the new tests are discovered with **no workflow change**. They use only loopback, in-memory keys and no secrets. CI's `check_trx.py` **fails on any skipped test**, so an opt-in live test cannot live in the suite (see section 8). Linux behaviour of the loopback TLS server (Kestrel + in-memory certificate) is not yet proven on GitHub; this is the main CI risk. **No CI result is claimed.**

## 8. Optional genuine Entra check (separate from the suite)

`evidence/09-live-entra-check.txt`: one read-only GET of Microsoft's public `common/v2.0/.well-known/openid-configuration` (no tenant, credentials or token). Once through the real `entra-metadata` pipeline (a temporary test, since removed) and once with `scripts/live-entra-check.sh` (curl, certificate verified): **HTTP 200, 1728 bytes, `jwks_uri` present**. Not part of the mandatory tests. No failure was caused against Microsoft.

## 9. Verification, flakiness and mutation checks

- **Flakiness** (`12a`, `12`): first pass found the process-wide meter leak (1 failure in 12) and a harness race I created; both were root-caused and fixed. After the fixes: 12 runs of the Resilience integration tests (parallel classes) + 3 runs of the whole integration project + 2 runs of unit `Http` = **17 runs, 0 failures**; the loop was stopped early on purpose (4 of 21 planned runs skipped). A later full run showed 1 unit failure (`HalfOpen_AfterBreakDuration...`, 1-in-~50): cause = the harness's `RunAsync` advancing virtual time after the circuit had opened. Fixed by awaiting directly; **30 consecutive runs passed afterwards** and one final full run passed. 30 clean runs is supporting, not proof; the cause was removed analytically.
- **Mutation checks** (`14-mutation-checks.txt`, `scripts/mutation-checks.py`): 9 deliberate breakages, **9 caught**. M8 (total timeout ignored) first **survived** because my test ended by retry exhaustion; its bound was tightened and M8 is now caught.
- **Review:** no private keys, tokens, connection strings or db/trx files in the 30 changed files (`15-secret-scan.txt`). The loopback certificate and RSA keys are generated in memory per run; the server only ever holds the public key.

## 9a. Independent review finding (Copilot, Medium): `invoker.SendAsync` returned from a `using` scope

**Verdict: not a functional defect; the code was still improved.** Claim: the invoker could be disposed before the request completes, releasing the factory's handler chain under an in-flight request. Checked against the runtime source (`HttpMessageInvoker`): `_disposed` is read only when `SendAsync` **starts**, and `Dispose` disposes the handler only when `disposeHandler` is true. Ours is `false`, so disposing the invoker never touches the chain or an in-flight request.

**Correction (minimum, hygiene):** `FactoryChainHandler.SendAsync` is now `async` and awaits `invoker.SendAsync(...)` inside the `using`, so the invoker and the chain reference stay in scope for the whole call. Cancellation and exceptions propagate unchanged (no catch); `disposeHandler: false` and factory ownership are unchanged.

**Beyond awaiting (response body):** awaiting `SendAsync` returns at the response headers, so the body is read afterwards and nothing in our code references the chain any more. New test `InFlightBackchannelResponse_SurvivesHandlerRotationAndFactoryCleanup` drives the real `BackchannelHttpHandler`: (1) a request whose headers arrived but whose body the server holds behind a gate (no timing); (2) the factory rotates (1 s lifetime, bounded polling) and a new request is carried by the new chain (per-chain request counters: chain 1 = 1, chain 2 >= 1); (3) GC plus the factory's 10 s cleanup (bounded 40 s wait) run while the body is unread; (4) the gate is released and the body of the original request is read intact. **Measured: the factory did dispose the original chain while its body was still in flight (`True` in all 3 runs), and the body was still delivered.** So no keep-alive wrapper on the response content is needed; a disposed expired `SocketsHttpHandler` does not cut a response already in use.

**Does the test detect the original defect?** No: it also passes on the original code (`evidence/16`), which confirms there was no functional defect to detect. It is a regression test for the lifetime guarantee (rotation + cleanup + in-flight body), not for the hygiene change. **Limitations:** the cleanup is driven by a 10 s factory timer and GC, which the test cannot control, so it takes about 13 s and the "disposed while in flight" observation is recorded, not asserted; if GC did not collect in 40 s the test would still pass without having exercised disposal.

## 10. Known limitations and tradeoffs

- CI not run; Linux TLS loopback unproven on GitHub.
- First sign-in after an unknown-`kid` rotation can still be 401: IdentityModel refreshes in the background (existing library behaviour, unchanged).
- A first-ever metadata fetch can take up to the 10 s total budget during an outage before failing closed (401).
- A 429 or 5xx counts against the breaker, and so do POST failures; a throttling IdP can open the circuit (policy choice).
- `MinimumThroughput` 10 and `BreakDuration` 15 s remain judgement values.
- Time-based handler tests use real timers (1 s minimum lifetime), so they cost about 15 s in the unit project.
- The TLS pin in tests trusts one in-memory certificate; that code is test-only.
- Azure Monitor export of the new meter not exercised. Container-dispose does not dispose the active chain (framework behaviour).

## 11. Reproduce

```bash
dotnet build QuotesApi.slnx -c Release --no-incremental
dotnet test QuotesApi.slnx -c Release --no-build --blame-hang-timeout 5m --blame-hang-dump-type none   # SQL Server tests need Docker
dotnet test QuotesApi/Quotes.Tests.Integration/Quotes.Tests.Integration.csproj -c Release --no-build \
  --filter "FullyQualifiedName~Quotes.Tests.Integration.Resilience" --logger "console;verbosity=detailed"
python Day5/piece6/attempt2/scripts/mutation-checks.py        # from QuotesApi/
bash Day5/piece6/attempt2/scripts/live-entra-check.sh         # optional, one read-only GET
```

## 12. Evidence index (`evidence/`)

00 baseline, 16/17 Copilot finding (original vs fixed code), 09 live Entra check, 10 build, 11 full regression, 12a first flakiness pass, 12 flakiness after fixes, 13 / 13b real-network, telemetry and unit output, 14 mutation checks, 15 secret scan. The original `Day5/piece6/evidence/01-retry-logs.txt` now carries a correction note: the sample 200.1, 643.1, 781.1 ms **is** strictly increasing; jitter can make delays non-monotonic in other runs; the recorded values are unchanged.
