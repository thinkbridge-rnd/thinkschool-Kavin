# Day 21 — HybridCache (L1 memory + L2 Redis) with stampede protection

Branch `day21-piece1-hybridcache`, based on `day20-piece1-transactional-outbox` (`5fd61bd`). Nothing is committed or pushed.

## Objective

Cut SQL reads and latency on the hottest read endpoint, `GET /api/quotes`, using Microsoft's `HybridCache`
(L1 in-process memory, L2 Redis) and its built-in stampede protection, without changing the API
contract, the business rules or the Day 20 outbox.

`BUSINESS-RULES.md` does not exist in this repository. The rules used were `CLAUDE.md`, the domain code
(`Quote`, `PaginationRules`, `AuthorizationPolicies`) and the Day 20 README.

## Architecture

**Before:** `GET /api/quotes` → endpoint → `QuoteRepository.GetAllAsync` → one SQL query per request.

**After:**

```text
GET /api/quotes?page&size
  validation (unchanged: 400 on bad page/size, before the cache is touched)
  → QuoteListCache.GetPageAsync
       cacheable? (page <= MaxCachedPage and size in {10,20,50,100})
         no  → straight to the database, exactly as before
         yes → HybridCache.GetOrCreateAsync("quotes:list:v2:{epoch}:g{generation}:{page}:{size}")
                 L1 hit  → return (no I/O)
                 L1 miss → L2 (Redis) hit → return, refill L1
                         → L2 miss → ONE shared factory call → SQL (own DI scope) → fill L2 + L1
                 (L2 is not read while it is distrusted, see "Invalidation")

POST/DELETE (unchanged flow) → QuoteRepository commits (quote + outbox row in one transaction)
  → InvalidatingQuoteRepository (decorator) → QuoteListCache.InvalidateAllAsync (after the commit):
       generation++ first, then remove the retired generation's keys (this process's epoch only)
```

Only the list is cached. `GET /api/quotes/{id}` is **not** cached: the delete endpoint uses it for its
existence and ownership check, and a stale value there would be an authorization risk. The service path
`/api/service/quotes` is not cached either (separately authorised, not the hot path).

## Files changed

| File | Why |
|---|---|
| `QuotesApi/Caching/QuoteCacheOptions.cs` | Settings (`Caching:*`) with validation |
| `QuotesApi/Caching/QuoteCacheEpoch.cs` | Random 128-bit name of one process lifetime, part of every cache key (singleton, see "Process epoch") |
| `QuotesApi/Caching/QuoteListCache.cs` | Key scheme with generation, `GetOrCreateAsync` with its own DI scope, bounded explicit invalidation, L2 distrust |
| `QuotesApi/Caching/QuoteCacheMetrics.cs` | Turns HybridCache's EventSource events into `System.Diagnostics.Metrics` counters |
| `QuotesApi/Caching/InvalidatingQuoteRepository.cs` | Decorator: invalidates after a committed create/delete; reads pass through |
| `QuotesApi/Extensions/CachingExtensions.cs` | `AddQuoteCaching`: HybridCache, optional Redis L2 (500 ms timeout defaults), metrics, decorator registration |
| `QuotesApi/Extensions/QuoteEndpointExtensions.cs` | Anonymous list endpoint uses the cache (same JSON; no longer passes the request's repository into it); everything else untouched |
| `QuotesApi/Extensions/TelemetryExtensions.cs` | Registers the `QuotesApi.Cache` meter with OpenTelemetry (one line) |
| `QuotesApi/Program.cs` | One line: `AddQuoteCaching` |
| `QuotesApi/QuotesApi.csproj` | `Microsoft.Extensions.Caching.Hybrid` 10.11.1, `...StackExchangeRedis` 10.0.16 (MIT; no vulnerable or deprecated packages in any project) |
| `Quotes.Tests.Integration/QuoteListCacheTests.cs` | 32 behaviour tests (one moved to the concurrency class; 3 for failed or no-op writes) |
| `Quotes.Tests.Integration/QuoteListCacheConcurrencyTests.cs` | 5 tests: overlap, caller cancellation, loader failure, in-flight read versus write (L1 and L2) |
| `Quotes.Tests.Integration/QuoteCacheMetricsTests.cs` | 4 counter tests (reconciliation, no double counting) |
| `Quotes.Tests.Unit/Caching/InvalidatingQuoteRepositoryTests.cs` | 7 tests: when the decorator invalidates (only after a committed write), and that a failed write or a no-op delete does not advance the generation |
| `Quotes.Tests.Integration/DatabaseFailureInjector.cs` | Test helper only: optional `writesOnly` so a test can fail the write while the reads before it succeed (default behaviour unchanged) |
| `Quotes.Tests.Unit/Configuration/QuoteCachingConfigurationTests.cs` | 19 options/config tests (4 for the Redis timeout defaults) |
| `Day21/piece1/benchmark/*`, `evidence/*` | k6 scripts, validated harness, raw results |

Not touched: `QuoteRepository`, `QuoteCreationService`, all of `Messaging/Outbox`, migrations, auth, `ci.yml`, appsettings.
The tracked diff against the Day 20 commit is 5 files (+47/−10): the 4 application files (+26/−2) and the existing test helper `DatabaseFailureInjector.cs` (its `writesOnly` option; default behaviour unchanged). Everything else is new files.

## Configuration

| Setting | Default | Meaning |
|---|---|---|
| `Redis:ConnectionString` | unset | **Secret.** Unset = L1 only (local runs, CI). Set via User Secrets or env var `Redis__ConnectionString` |
| `Caching:LocalExpiration` | 10 s | L1 lifetime; also the staleness bound on a replica that did not do the write |
| `Caching:Expiration` | 60 s | Total lifetime (L2). Also the length of the L2 distrust period |
| `Caching:MaxCachedPage` | 20 | Higher pages are never cached (stops key-flooding by anonymous callers) |
| `Caching:InvalidationTimeout` | 250 ms (max 5 s) | Bound for the whole distributed invalidation after a write |

Redis: `AbortOnConnectFail=false` is forced in code, so Redis being down at startup does not stop the API.
`connectTimeout`, `syncTimeout` and `asyncTimeout` default to **500 ms in code** when the connection string does not set them
(the library default is 5000 ms each). A value written in the string always wins, including `5000`; the check reads the string,
because `ConfigurationOptions` cannot tell "default" from "set to the default". The commands below set them explicitly anyway.
**Only `syncTimeout` supplied:** StackExchange.Redis itself derives `asyncTimeout` from it (measured on 2.7.27: `syncTimeout=1234` alone gives
`asyncTimeout=1234`; scratchpad probe, not stored). This code does **not** follow that rule: a missing `asyncTimeout` is set to 500 ms,
and so is a missing `connectTimeout`. An explicit `asyncTimeout` is always preserved. This matters because HybridCache uses the
asynchronous path, so a lone `syncTimeout=2000` does not lengthen the timeout HybridCache actually waits; set `asyncTimeout` as well to change it.
(Pinned by `..._SettingOneTimeout_DefaultsOnlyTheOthers`.)
Local development uses a Docker container bound to `127.0.0.1` only, with `requirepass` and an AOF volume:

```bash
docker run -d --name quotes-day21-redis -p 127.0.0.1:6379:6379 -v quotes-day21-redis-data:/data \
  redis:7.4-alpine redis-server --requirepass "<generated>" --appendonly yes
dotnet user-secrets set "Redis:ConnectionString" \
  "127.0.0.1:6379,password=<generated>,abortConnect=false,connectTimeout=500,syncTimeout=500,asyncTimeout=500"
```

Use `127.0.0.1`, not `localhost`: on Windows `localhost` resolves to `::1` first, Docker publishes IPv4 only,
and the 500 ms connect timeout expires before the fallback (observed: every L2 call failed).
The password given to `docker run` is visible in `docker inspect` and the process list: acceptable for a local container only.
No credential is in any committed file.

### Redis TLS and network expectations (deployed environments)

The code does **not** enforce TLS; that is a configuration responsibility.

- Use TLS (`ssl=true`, for Azure Cache for Redis port 6380) and authentication; never expose Redis publicly. Allow only the API's network (private endpoint / VNet).
- Supply the connection string from the platform's secret store, never from a committed file.
- Cached values are trusted by the API: anyone who can write to Redis can change what `GET /api/quotes` returns. Treat Redis write access like database write access.
- The local 127.0.0.1, no-TLS container is a development convenience only.

## Cache key and expiry

`quotes:list:v2:{epoch}:g{generation}:{page}:{size}` (Redis adds the instance prefix `quotes-api:`). The **epoch** is a random
128-bit value (32 lower-case hex characters) generated once when the process starts (see "Process epoch"). The **generation** is a
per-process counter that every invalidation increments (see "Generation"). No user or tenant part: the
endpoint is anonymous and quotes have no tenant, so every caller gets identical data. The version (`v2`) is bumped when the
cached shape or the key layout changes; `v2` added the epoch, so entries written under `v1` are never read and simply expire. The cached value is `QuoteResponse` (the public JSON shape), never the `Quote` entity.

## Stampede protection

`HybridCache.GetOrCreateAsync` shares one factory call between all concurrent callers of the same key;
no custom locking exists in the code. Different keys do not block each other.

## Invalidation

After a **committed** create or delete, the decorator removes every key the cache can hold
(20 pages × 4 sizes = 80 keys, from L1 and L2). Removal never fails the request: the write already succeeded.

**Decision made on evidence: no `RemoveByTagAsync`.** The first implementation used a tag. Unit and in-process
tests passed, but a real API process against real Redis returned the *old* list after a committed write
(read, write, read: stale in most processes, fresh in some, depending on timing). I could not find the root cause, so I did
not rely on it: explicit key removal, over a small fixed key set, has no timestamp logic. The cost: invalidation work grows
with `MaxCachedPage × sizes`, and only sizes 10/20/50/100 are cached.

### Bounded invalidation (review fix)

Before: 80 removals each waited for their own Redis timeout. Now all 80 are started together and the **whole** distributed part
is awaited for at most `InvalidationTimeout` (250 ms). Every `RemoveAsync` clears L1 synchronously when it starts, so memory is
cleared whatever Redis does. On failure or timeout it logs one warning (outcome, number of keys, elapsed time, timeout, distrust
end time) and increments `quotes.cache.invalidation.failures`. The write still returns `201`.

| Figure | Value | Kind | Source |
|---|---|---|---|
| Write while Redis is down, final build | **0.27 s**, HTTP 201 | measured | `evidence/verify-redis-output.txt` |
| Write while Redis is down, before the change | 0.84–1.2 s | measured during the review | review-session run, **raw output not stored in the repository** |
| Write while Redis is down, final build, 5 writes | 0.26–0.33 s (`Elapsed=256ms`, `Timeout=250ms` in the log) | measured during the review | review-session run, not stored |
| Healthy write (includes the database) | 7–12 ms, median 7.1 ms | measured during the review | review-session run, not stored |
| Why 250 ms | a healthy 80-key invalidation fits inside a 7–12 ms write, so 250 ms is a wide margin for a slow but working Redis | **inferred** from the line above | n/a |

Anything slower than the timeout is treated as a failure (and distrusts L2, below).

### Generation: in-flight reads versus invalidation (review fix)

Race, found by reading the HybridCache 10.11.1 source and reproduced in a throwaway probe against it (**a scratchpad experiment; the probe
and its output are not stored in the repository, so this reproduction is not repository evidence**; the repository evidence is the red-then-green
regression tests below): a request loads page 1 from SQL
(2 quotes), a write commits and the invalidation runs (nothing is cached yet, so it removes nothing), then the old load finishes and
stores its 2-quote page. `RemoveAsync` does not touch a load in progress, so the stored page is served until it expires
(L1 10 s, L2 60 s). A request that arrives after the removal but while the old load is still open also joins it.

Fix: every invalidation first increments a process-wide generation (`Interlocked`), then removes the retired generation's keys.
A load keeps the key it started with, so its late result is stored under a generation no current request reads. Requests after the
write compute keys with the new generation. The bound of 80 keys (pages 1..`MaxCachedPage` x 4 sizes, with the defaults) applies **per generation**, not in total.
A retired generation's entries are removed at invalidation, but a load that was still running then writes its result afterwards, under the
retired generation's key. Nothing removes that entry: it expires by its own lifetime (L1 `LocalExpiration`, L2 `Expiration`). So under frequent
writes combined with slow loads, entries of several old generations can briefly coexist in memory and in Redis; the number is limited by the
number of loads in flight at each write, each living at most `Expiration`, and none of them is ever read.

**Limitation, stated plainly:** the generation lives in this process. It closes the race inside one process, for both L1 and L2.
It does **not** make replicas consistent: another instance's generation does not change when this one writes.
(An earlier version of this README said replicas that drift apart in generation number only "lose some L2 reuse, not correctness". That was
**wrong**: see the next section.)

### Process epoch (third review round: Copilot P1, generation collisions)

**Defect.** The generation is a per-process counter that starts at 0, and it was part of a key in a Redis shared by every instance.
Two instances, or one instance before and after a restart, therefore reach "generation 1" with different data and used the **same key**.
Reproduced against the real `QuoteListCache` with a shared custom L2 (the tests below, red before the fix): instance A writes (g0 to g1) and
caches page 1 under `...:g1:1:10`; instance B writes (also g0 to g1) and reads: it was served A's page and **missed its own committed write**.
A restart did the same: the new lifetime's first write moved it to g1 and it read the previous lifetime's g1 entry (up to 60 s in L2).
Single-process tests could never see this, which is why the earlier audits and the real-Redis script (one process) passed.

**Fix (approved design A).** Every key also carries a random epoch, generated once per process (`QuoteCacheEpoch`, 16 bytes from
`RandomNumberGenerator`, singleton, constant for the lifetime of the process). Each lifetime has its own key namespace, so a collision between
two lifetimes is impossible in practice (128 random bits). Invalidation increments this process's generation and removes only
this process's retired keys, as before.

**What the epoch does and does not do.**

- It prevents key collisions between instances and across restarts, so the instance that performed a write always reads its own write.
- It is **not** cross-instance invalidation and **not** distributed consistency. An instance neither reads nor removes another
  instance's entries, so each instance effectively has a private L2 namespace: Redis no longer shares cached pages between instances or across
  restarts, and its stampede protection is per instance. Orphaned entries of dead lifetimes live until their own expiry (60 s).
- Alternatives considered and not built: a shared version token in Redis (restores sharing and bounds cross-instance staleness to a
  second or two, but needs an outage state machine), invalidation messages through the Day 20 outbox (the outbox carries no delete event, consumers
  compete instead of fanning out, messaging is optional), and a version row in SQL updated in the write transaction (the only durable
  guarantee, but it needs a migration and touches the Day 20 write path). The shared token is the follow-up if replicas must see writes within seconds.

### Factory scope (review fix)

HybridCache runs one shared factory per key; the request that started it may be cancelled while others still wait, and ASP.NET then
disposes that request's DI scope. The factory used to capture the first request's `IQuoteRepository` (and so its `DbContext`), and the
waiting requests got `ObjectDisposedException` (HTTP 500); reproduced with the real package in a scratchpad experiment (not stored in the
repository; the stored evidence is the regression test, which failed with HTTP 500 before the fix and passes after it). The factory now receives an
`IServiceScopeFactory`, creates its own scope, resolves `IQuoteRepository` inside it and disposes the scope when the load ends.
Caller cancellation is unchanged: HybridCache cancels the shared token only when the last waiting caller has left.

### L2 distrust (review fix)

If the distributed removal fails or times out, Redis may still hold the old page, and it comes back once Redis is reachable
again, **even after fresh reads** (observed before the fix: fresh at +4 s and +24 s, stale at +49 s, fresh at +74 s).
Now the process that saw the failure stops *reading* L2 for `Expiration` (60 s, the longest an old L2 entry can live): a miss
goes to SQL, and the fresh value is still *written* to L2, which overwrites the old copy. L2 reads resume when the period ends.
Mechanism: `HybridCacheEntryFlags.DisableDistributedCacheRead` and a per-process timestamp; with a healthy Redis nothing changes.

| Check | Result | Kind | Source |
|---|---|---|---|
| Final build: 8 reads over 70 s after Redis returns | all fresh | measured | `evidence/verify-redis-output.txt` |
| Final build: outage during a write, 5 reads over ~100 s | 26/26 fresh each time | measured during the review | review-session run, not stored |
| Build without the fix, same script | 5 stale reads after recovery | measured during the review | review-session run, not stored |
| Before the fix: stale read ~49 s after recovery | observed once in a scripted run | measured during the review | review-session run, not stored |

The scope of this guarantee is narrow: see "Consistency model" below. It does **not** make the cache consistent across replicas.

## Observability

HybridCache 10.11.1 has no `Meter` of its own, but it does publish an `EventSource` (`Microsoft-Extensions-HybridCache`)
with one event per hit, miss, join and database load.
`QuoteCacheMetrics` listens to it and increments `System.Diagnostics.Metrics` counters on the meter `QuotesApi.Cache`, one
increment per library event, nothing derived: `quotes.cache.l1.hits`, `.l1.misses`, `.l2.hits`, `.l2.misses`, `.l2.failures`,
`.stampede.joins`, `.factory.executions` (database loads), `.factory.failures`, `.invalidation.failures`.
The meter is registered with OpenTelemetry (so Azure Monitor/OTLP exporters get it).

How they relate (checked in `QuoteCacheMetricsTests` and on every benchmark run):

```text
requests          = l1.hits + l1.misses
l1.misses         = factory.executions + stampede.joins + l2.hits        (the L2 lookup is skipped for joiners)
```

A request that joins a load already in progress is an L1 *miss* and a *stampede join*, but not a factory execution, so it is
never counted as a hit and never as a second database load. The EventSource is process-wide: counts mix if several caches live
in one process (this API has one).

**Naming matters:** "served without SQL" (1 − database loads / requests) is *not* a cache hit rate. It folds L1 hits, L2 hits and
joiners together. Reports below give the L1 hit rate, the L2 hit rate and the database-avoided figure separately.

## Tests

`QuoteListCacheTests` (32; counts are exact EF command counts, never time), `QuoteListCacheConcurrencyTests` (5), `QuoteCacheMetricsTests` (4), config tests (19), `InvalidatingQuoteRepositoryTests` (7), `QuoteListCacheEpochTests` (17, unit; 7 on two simulated instances sharing one custom L2 and 10 on the epoch type), plus 1 configuration test and 1 integration test for the epoch.
The tests that need to know "the other requests have joined" run in the non-parallel collection and wait for the join counter, bounded by a timeout;
no test waits a fixed time for something to "probably" have happened.

| Requirement | Test |
|---|---|
| First request = miss / next = hit | `GetQuotes_FirstRequest_QueriesDatabaseOnce`, `..._SecondRequest_IsServedFromCacheWithoutDatabase` |
| Keys independent | `GetQuotes_DifferentPages_AreCachedIndependently` |
| Concurrent, same key | `..._ConcurrentRequestsForColdKey_RunOneDatabaseQuery` (25 requests, first query held, waits until 24 have joined → 1 command) |
| First caller cancelled | `GetQuotes_FirstCallerCancelledWhileOthersWait_OthersStillSucceedWithOneQuery` (waits for the 3 joins and for the first request's DI scope to be disposed, then releases the load: 3 × 200, 1 command) |
| Loader fails | `GetQuotes_LoaderFails_FailureIsNotCachedAndALaterRequestRetries` (the failing load answers exactly 500; the retry returns the data; the success is then cached) |
| Failed or no-op write does not invalidate | `Create_DatabaseWriteFails_...`, `Delete_DatabaseWriteFails_...` (the write itself fails, 500, the cached page is still served with no query and no L2 removal, no cache warning), `Delete_QuoteNotFound_...`; unit: `InvalidatingQuoteRepositoryTests` (the generation is read through the keys an invalidation removes: `:g0:` first, `:g1:` after one invalidation; a failed write or a delete that deleted nothing between two invalidations does not move it to `:g2:`) |
| In-flight read vs write | `GetQuotes_ReadInFlightDuringACommittedWrite_NextReadIsNotTheStaleResult`, `..._StaleResultIsNotServedFromTheDistributedCacheEither` (the load is held after its query returned; a create commits and invalidates; the load is released) |
| Redis timeout defaults | `AddQuoteCaching_RedisStringWithoutTimeouts_...`, `..._WithTimeouts_KeepsTheExplicitValues`, `..._SettingOneTimeout_DefaultsOnlyTheOthers`, `..._ExplicitlySettingTheLibraryDefault_IsNotOverwritten` |
| Service path not cached | `GetQuotes_ServicePath_IsNotCached` (warms the public list, then two authorised service reads each run a query) |
| Concurrent, different keys | `..._ConcurrentRequestsForDifferentKeys_RunOneQueryEach` |
| Expiry | `..._AfterLocalExpiry_...`, `..._AfterFullExpiry_...` (fake clock) |
| Invalidation, all sizes | `..._AfterCreate_ReturnsTheNewQuote`, `..._EveryCachedSizeIsInvalidated` (×4), `..._AfterDelete_...` |
| Page boundary | `GetQuotes_PageEqualToMaxCachedPage_IsCached`, `..._PageBeyondMaxCachedPage_IsNeverCached`, `..._SizeOutsideTheCachedSet_...` |
| Pages above 1 invalidated | `..._AfterCreate_LastCachedPageIsInvalidated`, `..._AfterCreate_PageTwoShowsTheNewQuote`, `..._AfterDelete_PageTwoNoLongerShowsTheDeletedQuote` |
| L2 distrust | `..._AfterFailedDistributedInvalidation_DoesNotReadTheStaleDistributedEntry`, `..._InsideDistrustPeriodAfterL1Expiry_StillDoesNotRead...` |
| Recovery | `..._AfterDistrustPeriod_ReadsTheDistributedCacheAgain`, `..._AfterHealthyInvalidation_StillReadsTheDistributedCache` |
| Bounded invalidation | `Create_DistributedRemovalNeverCompletes_ReturnsPromptlyAndKeepsTheLocalInvalidation`, `Create_DistributedRemovalFails_LogsAWarningWithContext` |
| Redis unavailable | `..._DistributedCacheFailing_StillServesFromDatabase`, `Create_DistributedCacheFailing_StillSucceedsAndListIsFresh` |
| Counters | `ColdThenWarm...`, `AfterL1Expiry_CountsAnL2Hit...`, `ConcurrentColdRequests_CountEachJoinOnceAndOneDatabaseLoad` (waits for 24 joins; then 24 joins, 1 load, 25 misses, 0 hits), `FailedDistributedInvalidation_...` |
| Auth/business rules | `Delete_AfterListWasCached_StillChecksTheDatabase`, `..._InvalidPagination_Returns400AndTouchesNothing`, plus the existing suite |

**TDD / mutation evidence.** The review-fix tests were written first: of the 10 new cache tests, 4 failed before the
implementation (the stale-L2 test, the inside-distrust test, the hanging-removal test, the warning-context test); the rest
describe behaviour that already existed (boundary, pages above 1, healthy L2). Each guarantee was then broken on purpose against the finished code:

| Deliberate break | Tests that failed |
|---|---|
| `page < MaxCachedPage` (boundary off by one) | 1 (`PageEqualToMaxCachedPage_IsCached`) |
| Invalidate only page 1 | 3 (create last page, create page 2, delete page 2) |
| L2 distrust never applied | 3 |
| L2 distrust never ends | 1 (`AfterDistrustPeriod_ReadsTheDistributedCacheAgain`) |
| Timeout removed (4 s instead) | 1 (the hanging-removal test) |

Before these tests, the first two breaks passed all 20 older tests. All five were restored; the code is as listed.

**Second review round (reliability fixes), red then green.** Written first, run against the old code:

| Test | Before the fix | Why |
|---|---|---|
| First caller cancelled while others wait | **failed**: the 3 waiting requests got HTTP 500 | the factory used the cancelled request's disposed `DbContext` |
| In-flight read vs write (L1) | **failed**: 2 quotes, expected 3 | the old load stored its page after the invalidation |
| In-flight read vs write (L2) | **failed**: 2 quotes, expected 3 | same, read back from L2 after L1 expired |
| Redis timeouts default / one override | **failed**: 5000, expected 500 | no timeouts were set in code |
| Cold concurrent, loader failure, explicit timeouts, service path | passed | they guard behaviour that already held |

After the fixes all of them pass. Deliberate breaks of the finished code: service path routed to the cached handler → the service-path test fails;
generation never incremented → both in-flight tests fail; timeout defaults removed → 2 config tests fail. Sources were restored byte-identical.
Cleanup round, decorator broken on purpose: create invalidates even when the write throws → 2 unit tests and the integration create test fail;
delete invalidates even when nothing was deleted → 3 unit tests fail; delete invalidates even when the write throws → 4 unit tests and the integration
delete test fail. Note: an earlier draft of the integration delete test did not catch the last two (the delete endpoint reads the quote first, and
the armed failure hit that read, so the repository's delete never ran); that is why `DatabaseFailureInjector` got `writesOnly` and why the
decorator has its own unit tests.
The two timing-sensitive classes (`QuoteListCacheConcurrencyTests`, `QuoteCacheMetricsTests`) passed 6 consecutive runs of 9/9.

The in-process fake L2 and fake clock **cannot** reproduce the tag defect (it only showed in a separate process with real
Redis), so `benchmark/verify-redis.sh` is part of the evidence. It is manual and not in CI.

**Third review round (epoch), red then green.** `QuoteListCacheEpochTests` drives the real `QuoteListCache` once per simulated instance, each
with its own `HybridCache` (own L1), on **one shared custom `IDistributedCache`** (`SharedL2`, honours expiry on the fake clock and can be switched
off to simulate an outage). It is deliberately not `MemoryDistributedCache`: HybridCache ignores that type as an L2, so such a test would prove
nothing about L2. (I found this out when my first probe passed for that reason; an earlier L2 probe of mine had the same blind spot.)

| Test | Proves | Before the fix |
|---|---|---|
| `TwoInstances_ReachingTheSameGeneration_UseDifferentKeys` | both at g1, different keys, all under `v2:<epoch>` | **failed** (one `v1:g1` key) |
| `WritingInstance_AtTheSameGenerationAsAnotherInstance_SeesItsOwnWrite` | B's write is visible although A already cached g1 | **failed** (stale page) |
| `Restart_WithANewEpoch_DoesNotReuseTheOldLifetimesEntries` | new lifetime ignores the old lifetime's g1 entry still in L2 | **failed** (stale page) |
| `OtherInstance_StaysStaleUntilItsOwnEntryExpires_WhileTheWriterIsFresh` | the documented limitation, pinned: writer fresh at once; the other instance serves its page through L1 (10 s) and its own L2 entry (60 s), then loads | **failed** (it was already fresh through the collision, in the wrong way) |
| `InvalidatingInstance_RemovesOnlyItsOwnNamespace` | A removes only `v2:<epochA>` keys; B's entry is untouched | **failed** |
| `RedisDown_AfterARestart_ReadsAndWritesStillSucceedAgainstTheDatabase` | restart while L2 is down: reads and writes still work | passed (already true) |
| `RedisBackAfterAnOutage_RestartedInstanceServesTheCurrentData` | outage, restart, Redis back: current data | passed (already true; this one is covered by the L2 distrust more than by the epoch) |
| epoch type (10 tests) | 32 hex characters, 1,000 values all different, constant per instance, invalid values rejected | n/a (new type) |
| `AddQuoteCaching_RegistersOneEpochPerApplicationLifetime` | one epoch per service provider, different between providers | n/a |
| `GetQuotes_StoresTheEntryUnderTheKeyVersionAndTheHostEpoch` (integration) | the real host stores `quotes:list:v2:<its epoch>:g2:1:10` | n/a |

Deliberate breaks against the finished code (sources restored byte-identical, checked by checksum):

| Deliberate break | Tests that failed |
|---|---|
| epoch left out of the key | 9 unit (5 epoch, 4 decorator) + the integration key test |
| every lifetime gets the same epoch | 2 unit (uniqueness, one-epoch-per-lifetime) |
| key version left at `v1` | 6 unit + the integration key test |

The existing in-flight, stampede, failed-write and Redis-outage tests pass unchanged; `InvalidatingQuoteRepositoryTests` only gained the epoch
constructor argument and the new key prefix in two assertions.

### Full suite (local, Release, CI commands, 2026-12-31)

Four full runs are recorded (all local; there is no GitHub CI run for this branch). The first was before the reliability fixes of the
second review round; the other three are on the fixed code (the last one after the final cleanup, which added tests).

| Project | Before the reliability fixes | Fixed code, 2 runs | **Final code (latest run)** |
|---|---|---|---|
| Build | 0 warnings, 0 errors | 0 / 0 | **0 warnings, 0 errors** (exit code 0) |
| Tests.Domain | 29 passed | 29 passed | **29 passed** |
| Quotes.Tests.Unit | 459 passed | 463 passed | **470 passed** (26 Day 21 tests) |
| Quotes.Tests.Integration | 584 passed, 1 failed (of 585) | 589 passed, 0 failed | **591 passed, 1 failed** (of 592; 41 Day 21 tests) |
| Quotes.Tests.SqlServer (Testcontainers, Docker) | 55 passed | 55 passed | **55 passed** |

The latest `dotnet test` exit code was **1**, caused only by `CallerCancellation` (below, same `Expected: 1, Actual: 0` message as the baseline failures);
all 0 other tests failed, 0 skipped, 0 inconclusive (TRX counters). The two earlier runs of the fixed code passed it, which is what a flaky
test does: Day 21 neither fixed nor caused it. Integration grew from 584+1 to 592 in total: +4 with the reliability fixes, +3 with the cleanup
(failed create, failed delete, no-op delete), and one test moved between classes; none was removed or weakened. Unit grew by +4 (Redis timeout defaults) and +7
(`InvalidatingQuoteRepositoryTests`).

**After the epoch fix (local, Release, same commands):** build 0 warnings, 0 errors; Tests.Domain 29 passed; Quotes.Tests.Unit **488** passed
(+18 for the epoch); Quotes.Tests.Integration **592** passed, 1 failed of 593 (+1; the failure is again `CallerCancellation`, same message);
Quotes.Tests.SqlServer 55 passed. `dotnet test` exit code 1 because of that one test only. No test was removed, weakened or skipped.

Day 20 outbox/messaging tests, final code: Unit 84/84 (`Outbox`, `Messaging`, `QuoteCreationService`), Integration 4/4 (`QuoteCreateOutboxTests`, `DatabaseMigration`), SqlServer 1/1.
No file under `Messaging/Outbox`, no migration and no `QuoteRepository` change. Re-checked after the epoch fix: no tracked or untracked path matches
`Messaging`, `Outbox`, `Migrations`, `QuoteRepository.cs` or `QuoteCreationService`; the same Day 20 tests were run again: Unit 84/84, Integration 4/4, SqlServer 1/1.

Real-Redis verification of the fixed code (before the final cleanup, which changed tests and README only, no application code): `evidence/verify-redis-output-after-reliability-fixes.txt` (ALL CHECKS PASSED; run with the
timeouts removed from the connection string, so the in-code 500 ms defaults applied; write with Redis down 0.27 s; 8 of 8 reads fresh
after recovery; the keys show the generation, `...:g20:...` and `...:g21:...`; cold read with Redis down 0.83 s in that run).
The older `evidence/verify-redis-output.txt` (cold read 0.558725 s) is kept unchanged as the first stored run.

**Real Redis, epoch fix:** `evidence/epoch-35ebbf65-run2/verify-redis-output.txt`, binary `35ebbf651153…`, **ALL CHECKS PASSED (local)**: steps 1 to 3 as before
(write with Redis down 201 in 0.30 s, cold page read with Redis down 200 in 0.57 s, 8 of 8 reads fresh after recovery) and a new step 4 with **two real API
processes on the same Redis and database**: (a) the restarted process 1 and process 2 each write once, both reach generation 1, and process 2 reads
its own write; (b) process 2 is restarted while its old generation-1 entry is still in Redis, writes once and reads its own write and the earlier ones;
(c) Redis then holds 4 distinct epochs. The script also prints, but does not assert, that process 2 kept returning 21 quotes while the database held 22
(the documented cross-instance staleness). I did not run step 4 against the pre-fix binary, so the red evidence for the defect is the unit tests above.
Two earlier attempts are kept as evidence: `evidence/epoch-35ebbf65/` is a run of the first version of step 4 that hung (the background API
inherited the pipe of a `$(...)` command substitution under Git Bash, so the script waited for the API to exit; steps 1 to 3 had passed, step 4 never produced
a result and I stopped it by PID); the script was fixed to start the APIs without command substitution and with bounded waits.

**The flaky test** is `RealNetworkResilienceTests.CallerCancellation_StopsTheRealRequest_WithoutRetryOrCircuitFailure`.
It is a pre-existing timing race, **not caused by Day 21** and **not modified here**. Evidence (20 isolated runs each):

| Build | Failed | Passed |
|---|---|---|
| Day 20 baseline `5fd61bd` | **9 / 20** | 11 |
| Day 21 | **12 / 20** | 8 |

Every failure has the same message (`Expected: 1, Actual: 0`). The test cancels a request after 150 ms against its own loopback
server and asserts that the server saw one request; when the cancel fires before the request arrives, it sees none. It uses
no quote code. The 9 vs 12 difference is within the noise of a 20-run sample (not tested for significance).
It makes the suite unreliable; it needs its own fix. This is a *local* result; no GitHub CI run exists for this branch.

## Benchmark

Same machine, same dataset (SQLite, 5,000 quotes), same pattern for every variant: k6, 50 virtual users,
30 s, each request reads one of 10 hot pages (`page=1..10&size=50`) at random. Messaging off. Release builds.
`before` = the Day 20 commit `5fd61bd` built unchanged; `after-l1` = final build without Redis; `after-redis` = final build with Redis.
k6 runs on the same machine as the API and Redis, so absolute numbers only compare between columns, not to production.
Every run below went through `benchmark/run.sh` (single lock, port check, health check, k6 JSON validation, binary sha256 in
`*.meta.txt`): Day 20 build `a14456e0e036…`, Day 21 build before the epoch fix `5b2a68c90565…`. The final numbers for the **corrected build `35ebbf651153…`** are in the next section; the older tables after it are kept for the record.

**How to read the numbers.** *Measured* = taken from the raw files below, unchanged. *Computed* = plain arithmetic on measured
values (a ratio). *Inferred* = a conclusion I drew; it is not a measurement. Only the evidence under `evidence/final/` is used in this
README's benchmark tables. `evidence/first-build/` is an earlier campaign on the first Day 21 build (before the review fixes);
it is kept for the record, **superseded, and none of its figures are used below**. It contains its own, different count-mode run
(`first-build/count/`), which must not be mixed with `final/count/`.

| Table | Raw source (all under `Day21/piece1/evidence/final/`) |
|---|---|
| Perf, Day 20 | `perf/day20-run1..3/before-perf.k6.json` |
| Perf, Day 21 L1 only | `perf/day21-fixed-run1/after-l1-perf.k6.json`; `perf/day21-fixed-run2-preharness/…`; `perf/day21-fixed-run3-preharness/…` |
| Perf, instrumentation check | `perf/day21-firstbuild-run1..3-preharness/after-l1-perf.k6.json` |
| Count mode | `count/<variant>/<variant>-count.{k6.json,result.txt,counters.csv,meta.txt}` |
| Stampede | `stampede/rep1..3/<variant>/<variant>-stampede.{k6.json,result.txt,counters.csv}` |

### Corrected build `35ebbf651153…` (epoch fix): final numbers

All tables below are copied by `evidence/epoch-35ebbf65-bench/summarize.py` from the raw `*.result.txt` / `*.k6.json` files under
`evidence/epoch-35ebbf65-bench/runs/` (18 runs: perf, count and stampede, 3 runs each, for `after-l1` and `after-redis`; every run through
`benchmark/run.sh`, one at a time under the lock, port and leftover-process precheck, binary hash checked after every run, wall time of each run
10 to 43 s, the short ones being the stampede runs). The bulky per-run app logs and database copies were moved out of the repository (`NOTE-raw-logs.txt`). Driver and log: `campaign.sh`, `campaign.log`. Nothing was edited by hand.

| | |
|---|---|
| Binary | `QuotesApi.dll` sha256 `35ebbf651153ce3f7ccb504747ba0a5c7a020db9159084939a164fc8db5ae1c3` (Release, built from the working tree below) |
| Git | branch `day21-piece1-hybridcache`, HEAD `5fd61bd7c84a226f24b0caa406fbb3e8e4ca1540`, **nothing committed**: the change is the working tree |
| Working-tree hashes | tracked diff of `QuotesApi/` + `QuotesApi.slnx` vs HEAD `a2678282373a…`; 12 untracked files under `QuotesApi/` (path + content) `b6ad6ab092f4…`; identical before and after the campaign (`environment-before.txt`, `environment-after.txt`) |
| Machine | AMD Ryzen 5 7430U (6 cores, 12 logical), 15.3 GB RAM, Windows 11 (10.0.26300), .NET SDK 10.0.404, k6 v2.4.0, Redis `redis:7.4-alpine` in Docker on the same machine; k6, API and Redis all share this machine |
| Load | k6, 50 virtual users, 30 s, 10 hot pages (`page=1..10&size=50`) at random; 5,000 quotes in SQLite; messaging off; stampede: 200 concurrent requests for one cold page on a fresh process (and, for Redis, flushed Redis) |
| Commands | `Day21/piece1/evidence/epoch-35ebbf65-bench/campaign.sh` (calls `benchmark/run.sh after-l1\|after-redis perf\|count\|stampede <dir>`), see "Reproduce" |

**One attempt was discarded** (`evidence/epoch-35ebbf65-bench/invalid-run1-system-sleep/`, with a `NOTE.txt`): Windows entered modern standby
for about 13 minutes during the first perf run (Kernel-Power events 506 and 507), which showed up as a 617,887 ms maximum latency and 617 requests/s. It
is not used anywhere. The campaign was rerun with a keep-awake process and a guard that stops it if one run takes more than 120 s of wall time.

### Perf mode (EF command logging off, no counters)

| Variant | Run | Requests | req/s | p50 ms | p95 ms | p99 ms | max ms | Failed | DB commands |
|---|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 482871 | 16095 | 2.02 | 6.28 | 13.40 | 466.61 | 0 | n/a |
| after-l1 | 2 | 476482 | 15881 | 2.12 | 6.37 | 12.17 | 486.04 | 0 | n/a |
| after-l1 | 3 | 438770 | 14624 | 2.59 | 6.75 | 12.68 | 565.26 | 0 | n/a |
| **after-l1** | **median of 3** | | **15881** | **2.12** | **6.37** | **12.68** | | **0** | |
| after-redis | 1 | 481260 | 16036 | 2.02 | 6.50 | 13.06 | 666.64 | 0 | n/a |
| after-redis | 2 | 427368 | 14244 | 2.59 | 6.96 | 13.20 | 688.45 | 0 | n/a |
| after-redis | 3 | 448288 | 14942 | 2.04 | 6.88 | 13.69 | 846.41 | 0 | n/a |
| **after-redis** | **median of 3** | | **14942** | **2.04** | **6.88** | **13.2** | | **0** | |

### Count mode (EF command logging on: throughput is lower than perf mode)

| Variant | Run | Requests | req/s | p50 ms | p95 ms | p99 ms | max ms | Failed | DB commands |
|---|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 475135 | 15835 | 2.07 | 6.30 | 12.80 | 471.11 | 0 | 30 |
| after-l1 | 2 | 440969 | 14698 | 2.57 | 6.70 | 11.94 | 515.70 | 0 | 30 |
| after-l1 | 3 | 452842 | 15094 | 2.21 | 6.57 | 12.95 | 477.90 | 0 | 30 |
| **after-l1** | **median of 3** | | **15094** | **2.21** | **6.57** | **12.8** | | **0** | |
| after-redis | 1 | 472457 | 15748 | 2.13 | 6.25 | 12.36 | 651.86 | 0 | 10 |
| after-redis | 2 | 427778 | 14258 | 2.64 | 6.85 | 12.23 | 739.99 | 0 | 10 |
| after-redis | 3 | 430675 | 14354 | 2.25 | 6.87 | 13.86 | 663.50 | 0 | 10 |
| **after-redis** | **median of 3** | | **14354** | **2.25** | **6.85** | **12.36** | | **0** | |

### Cache counters in count mode

| Variant | Run | l1 hits | l1 misses | l2 hits | l2 misses | factory executions | stampede joins | Redis keyspace hits/misses |
|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 474987 | 148 | 0 | 0 | 30 | 118 | n/a |
| after-l1 | 2 | 440819 | 150 | 0 | 0 | 30 | 120 | n/a |
| after-l1 | 3 | 452646 | 196 | 0 | 0 | 30 | 166 | n/a |
| after-redis | 1 | 472235 | 222 | 20 | 10 | 10 | 192 | 40/23 |
| after-redis | 2 | 427628 | 150 | 20 | 10 | 10 | 120 | 40/23 |
| after-redis | 3 | 430525 | 150 | 20 | 10 | 10 | 120 | 40/23 |

### Stampede, cold key (200 concurrent requests for one page, empty cache, fresh process)

| Variant | Run | Requests | p50 ms | max ms | Failed | DB commands | factory executions | stampede joins | l2 misses |
|---|---|---|---|---|---|---|---|---|---|
| after-l1 | 1 | 200 | 443.46 | 460.79 | 0 | 1 | 1 | 199 | 0 |
| after-l1 | 2 | 200 | 586.88 | 602.58 | 0 | 1 | 1 | 199 | 0 |
| after-l1 | 3 | 200 | 483.94 | 496.94 | 0 | 1 | 1 | 199 | 0 |
| after-redis | 1 | 200 | 635.61 | 647.86 | 0 | 1 | 1 | 199 | 1 |
| after-redis | 2 | 200 | 724.28 | 738.93 | 0 | 1 | 1 | 199 | 1 |
| after-redis | 3 | 200 | 636.65 | 653.12 | 0 | 1 | 1 | 199 | 1 |

**Measured, in words (the medians are in the tables; the arithmetic is mine):**

- Perf mode, L1 only: median 15,881 requests/s, p50 2.12 ms, p95 6.37 ms, p99 12.68 ms. L1 + Redis: median 14,942 requests/s, p50 2.04 ms, p95 6.88 ms, p99 13.2 ms.
  0 failed checks and 0 failed requests in all 12 perf and count runs and in the 6 stampede runs.
- *Computed:* against the stored Day 20 median of 8,172 requests/s (build `a14456e0e036…`, unchanged, **not rerun for this campaign**, earlier session, same machine),
  the medians are 1.94 times (L1) and 1.83 times (L1 + Redis). Day 20 p50/p95/p99 were 4.61 / 11.63 / 22.26 ms.
- **L1 only versus L1 + Redis is not a measured difference:** the three runs of each overlap (14,624 to 16,095 against 14,244 to 16,036 requests/s). The Redis
  variant's maximum latency is higher in every run (667 to 846 ms against 467 to 565 ms in perf mode) and its stampede p50 is higher (636 to 724 ms against
  443 to 587 ms). That is a **cold-start cost on the first requests, not a steady-state difference**; the measurements, the source reading and what remains
  unproven are in "Extra latency of the Redis variant on cold requests" below.
- **Compared with the earlier build `5b2a68c90565…`** (L1-only median 14,344 requests/s, range 12,800 to 15,105): the corrected build's range is 14,624 to 16,095.
  That is not distinguishable given the spread, and I make no claim that the epoch fix changed throughput. The key is a longer string; nothing else changed on the hot path.
- Count mode: database commands during 30 s of load: **30** (L1 only) and **10** (L1 + Redis) in all three runs, against 214,968 on Day 20 (stored). Same
  reconciliation as before: each request is exactly one L1 hit or one L1 miss; with Redis, 10 loads + 20 L2 hits = the 30 reloads that L1-only does from SQL (L1 lives 10 s,
  10 keys, 30 s). The Redis server counters are identical in the three runs (keyspace hits 40, misses 23).
- Stampede: 200 concurrent requests for a cold page ran **1** database command, 1 factory execution and 199 stampede joins in all six runs (Day 20: 200 commands).
  Latency here is all cold-start latency (every request waits for the first load), so the percentile columns are not a performance claim; see "Extra latency of the Redis variant on cold requests".
- **What these runs do not show:** nothing here measures cross-instance behaviour. Every benchmark is one process; with the epoch, a second instance would
  load from SQL for its own namespace instead of finding the first instance's entry in Redis, so the L2 sharing benefit is not measured and, by design, not delivered.

#### Extra latency of the Redis variant on cold requests

The Redis variant's higher maximum latency and higher stampede p50 were looked at again after the campaign, from the per-request lines in the
application logs of the 12 perf and count runs (the logs themselves are no longer in the repository, see `NOTE-raw-logs.txt`; the figures
below are what I read from them), the stored `*.result.txt` files and the HybridCache source. Kept apart on purpose:

**Measured (directly from the raw files)**

- In every one of the 12 perf and count runs, for both variants, **exactly 50 requests took longer than 200 ms**, which is the number of virtual users: each
  virtual user's first request. Every other request in those runs, about 430,000 to 480,000 per run, was faster than 200 ms. The 50 slow ones were all at the
  very start of the load.
- The slowest request recorded by the application (server side) was 456 to 532 ms without Redis and 641 to 831 ms with Redis. Paired by repetition and
  mode, the Redis run was slower by about 180 to 300 ms.
- The stampede p50 (all 200 requests are cold) is 137 to 192 ms higher with Redis, run by run (636, 724, 637 ms against 443, 587, 484 ms).
- Steady state is not different: the medians and p95 of the two variants overlap run to run (see the perf and count tables), and no Redis failure or
  timeout warning was logged in any of the 12 runs.
- Redis server-side time per command is tiny: in count run 1, `GET` 3 µs, `HMGET` 2.6 µs per call, `HMSET` 334 µs; in stampede run 1, `HMSET` 544 µs
  (`INFO commandstats`). These are server-side figures only; they exclude the network, the client library and connection setup.

**From the HybridCache 10.11.1 source** (`DefaultHybridCache.StampedeStateT.cs`, method `BackgroundFetchAsync`, commit
`4ce23635cd1397ca82f7bc4e1acaa5eb4a79fb53`; I read a copy kept in the session scratchpad, so this is not repository evidence): on a cold miss the shared
work first awaits the L2 read, then runs the factory (SQL), then serializes the value, and then sets the shared result, which releases every waiting
caller. Only after that does it await the L2 write. The source's own comment says everything after setting the result "happens in the background, from the
perspective of the calling code".
So the L2 read and the serialization are on the request's critical path; **the L2 write is not**. A failed or slow write cannot delay the request that
triggered it.

**Inferred, not measured**

- The extra 180 to 300 ms is therefore most likely spent in the L2 read of a cold key (the first Redis operation of the process), plus serializing the
  value. Candidates inside that are establishing the Redis connection (the Redis cache connects on first use, from my knowledge of the library, not inspected
  here), the TCP and authentication handshake, and first-use JIT compilation of the Redis client and serialization code. **No measurement separates these, so I do
  not claim which of them it is, or how the 180 to 300 ms divides.** Nothing in the data excludes JIT as the larger part.
- That the write contributes nothing to the request that triggers it follows from the source reading above; I did not measure it.

**What this means.** The extra latency belongs to the first requests of a fresh process, at most one load of each key, on a cold L1 and cold Redis
(these runs also flush Redis first). About 50 of roughly 430,000 to 480,000 requests are affected, and the medians, p95 and p99 are not. It
must not be read as the per-request cost of Redis in steady state, and it is not a measurement of what a request pays when only L1 expires and L2 is
warm (that case is the 20 L2 hits in count mode, whose latency was not separated out). A warm start of a restarted instance would pay a cold cost again, because
with the epoch its namespace is new.

### Earlier build `5b2a68c90565…` (before the epoch fix): perf mode (throughput and latency; EF command logging off, no counters)

| Metric | Day 20 (3 runs, median) | Day 21 L1 only (3 runs, median) | Day 21 L1 + Redis |
|---|---|---|---|
| Requests/sec | **8,172** (8,658 / 8,127 / 8,172) | **14,344** (15,105 / 14,344 / 12,800) | not measured (see below) |
| p50 | 4.61 ms | 2.35 ms | n/a |
| p95 | 11.63 ms | 7.19 ms | n/a |
| p99 | 22.26 ms | 13.11 ms | n/a |
| Failed checks / requests | 0 / 0 | 0 / 0 | n/a |

- Day 21 L1-only: run 1 was produced by the validated harness; runs 2 and 3 by the earlier version of the script (same k6 script, seed
  and conditions) before it recorded the binary hash, so they are identified by directory only (`*-preharness`).
- **(Superseded: the corrected build now has three perf-mode runs for the Redis variant, see the next section.) The Redis variant had not had three dedicated perf-mode runs on this build.** There is no perf-mode Redis figure in this
  README. The only Redis throughput on the final build is its single count-mode run below (EF logging on), which cannot be compared with this table.
- Run-to-run spread on this machine is large: the three Day 21 L1-only runs range from 12,800 to 15,105/s (measured), so differences of
  about that size between variants mean nothing.
- Instrumentation cost (computed from `day21-firstbuild-run1..3-preharness`, the first build without the counters listener):
  median 14,129/s over 3 runs, against 14,344/s for the final build. The two are not distinguishable within the spread; this does not
  prove the listener is free.

### Earlier build `5b2a68c90565…`: count mode (DB queries and cache counters; EF command logging on, **throughput lower than perf mode**)

One 30 s run per variant (measured rows below; rows marked *Computed* are ratios of those measurements).
Do not compare these throughputs with the perf-mode table.

| Metric | Day 20 | Day 21 L1 only | Day 21 L1 + Redis |
|---|---|---|---|
| k6 requests | 214,968 | 424,389 | 428,581 |
| Requests/sec | 7,165 | 14,146 | 14,284 |
| p50 / p95 / p99 | 5.31 / 12.95 / 25.31 ms | 2.15 / 6.65 / 12.89 ms | 2.17 / 6.86 / 13.01 ms |
| Database commands (EF log) | **214,968** | **30** | **10** |
| L1 hits | n/a (no cache) | 424,239 | 428,403 |
| L1 misses | n/a | 150 | 178 |
| L2 hits / L2 misses | n/a | n/a (no Redis) | 20 / 10 |
| Stampede joins | n/a | 120 | 148 |
| Factory executions (database loads) | n/a | 30 | 10 |
| *Computed:* L1 hit rate (L1 hits ÷ requests) | n/a | 99.965 % | 99.958 % |
| *Computed:* L2 hit rate (L2 hits ÷ L2 lookups) | n/a | n/a | 66.7 % (20 of 30) |
| *Computed:* requests that did not run SQL (1 − database loads ÷ requests); **not** a cache hit rate | 0 % | 99.993 % | 99.998 % |
| Failed checks / requests | 0 / 0 | 0 / 0 | 0 / 0 |

**Reconciliation (exact, no difference):**
- L1-only: 424,239 + 150 = 424,389 = k6 requests. 150 misses = 30 loads + 120 joins + 0 L2 hits.
- Redis: 428,403 + 178 = 428,581 = k6 requests. 178 misses = 10 loads + 148 joins + 20 L2 hits.
- Database commands from the EF log equal factory executions (30 and 10); on Day 20 they equal the request count.
- Why 30 vs 10 loads (*inferred*, and consistent with the counters): L1 lives 10 s, so over 30 s each of the 10 keys is reloaded from SQL
  three times without Redis; with Redis the first load fills L2 and the two later L1 expiries are L2 hits (10 keys × 2 = 20).
- Redis server `commandstats` for the Redis run: `HMGET` 31, `HGET` 31, `HMSET` 10, `EXPIRE` 10, `GET` 1; keyspace hits 40, misses 23
  (the 23 misses include lookups that find nothing). These are server-wide counts.

How the counters were read: from outside the process with `dotnet-counters collect --counters QuotesApi.Cache` at one sample per second
(dev tool, not a dependency), summed after the app exited so the file was complete. The Day 20 build has no cache, so it has no counters.

### Earlier build `5b2a68c90565…`: stampede, cold key (200 concurrent requests, one page, empty cache, fresh process)

Three runs per variant (`evidence/final/stampede/rep1..3/`):

| | Day 20 | Day 21 L1 only | Day 21 L1 + Redis |
|---|---|---|---|
| Concurrent cold requests | 200 | 200 | 200 |
| Database commands (3 runs) | **200, 200, 200** | **1, 1, 1** | **1, 1, 1** |
| Factory executions | n/a | 1, 1, 1 | 1, 1, 1 |
| Requests served through a stampede join | n/a | 199, 199, 199 | 199, 199, 199 |
| L1 misses (all 200 start as misses) / L2 misses | n/a | 200 / n/a | 200 / 1 |
| Failed checks / failed requests | 0 / 0 | 0 / 0 | 0 / 0 |

Duplicate database loads are prevented: 1 load + 199 joins = 200 in all six Day 21 runs, and the EF log shows 1 command.
Latency percentiles are not reported for this test (200 requests including first-request warm-up).

Reading (*inferred*, not measured): SQLite on the same machine is cheap, so the gain here is probably smaller than it would be against a
networked SQL Server; the improvement comes from removing EF Core and SQLite work, not a network hop. In the count runs L1-only and
L1 + Redis gave 14,146 and 14,284 requests/s (one run each), which is not a difference. L2's expected value is sharing entries between
replicas and surviving restarts; this single-replica benchmark does not test that.

### Benchmark integrity

A first attempt to benchmark the final build was **discarded** (`final2`: two campaigns ran at once on one port, so no run could be
attributed to a variant; `new1`: a counters file summed before the collector had finished writing). Neither is stored or used. The
harness was then fixed (lock, port check, health check, output validation, exit codes, `n/a` instead of `0` for unmeasured values) and
tested with 28 checks before the valid runs above.

## Redis unavailable: measured

`benchmark/verify-redis.sh` runs a real API process against the Redis container, stops the container, writes, restarts it,
and reads for 70 s (`evidence/verify-redis-output.txt`, one clean run, all checks passed).

| Scenario | Measured |
|---|---|
| 20 × (read, write, read), real Redis | 20/20 fresh |
| Cold read of an uncached page while Redis is down | 200 in **0.558725 s** (stored evidence, `verify-redis-output.txt`); warm (L1) reads are unaffected. Cause *inferred*: the 500 ms Redis timeout is paid on the L2 read and again on the L2 write, so up to about 1 s |
| Write while Redis is down | 201 in 0.27 s |
| Page 1 right after that write, Redis still down | fresh (21 quotes) |
| 8 reads over 70 s after Redis returns | all fresh; no old page reappears |
| Logs (same run) | `Cache backend read failure` ×1, `Cache backend write failure` ×2, the invalidation warning ×1; no flood |

The epoch-fix run (`evidence/epoch-35ebbf65-run2/`) measured the same scenarios again: write with Redis down 201 in 0.30 s, cold page read 200 in 0.57 s, 8 of 8 reads fresh after recovery.
The cold-read time varies between runs. Five earlier runs of the same script, kept only in a scratchpad (**not** stored in the
repository, so not reproducible from it), gave 1.26, 0.56, 1.35, 0.78 and 0.68 s: 0.56–1.35 s. An earlier version of this README
quoted 1.26 s, which is the first of those runs; it is not in any stored evidence file and is not the stored figure.
A separate probe against StackExchange.Redis 2.7.27 with Redis unreachable and the library's default 5 s timeouts measured a
cold `GetOrCreate` at 5–10 s (about 20 s once against a black-holed host); with 500 ms timeouts, about 1 s (first call 2.5 s).
That probe is also scratchpad-only; it is why the 500 ms defaults are now applied in code.

## Consistency model

**This is not distributed consistency and there is no immediate cross-instance invalidation.** The guarantees are deliberately narrow.

| Guarantee or limit | Status |
|---|---|
| Each application instance has an **independent cache namespace** (`quotes:list:v2:{epoch}:…`); it never reads or removes another instance's entries | By design; tested with two instances on one shared L2 and in the real two-process Redis run |
| A **successful write invalidates the writing instance's cache** (L1 at once; its own L2 keys removed, bounded at 250 ms). The writing instance always reads its own write | Tested (unit, integration, real Redis) |
| A **restart generates a new namespace**; entries of the previous lifetime are never read and expire on their own (up to 60 s) | Tested (unit, real Redis restart) |
| **Other instances can serve stale data until their own entries expire**: up to `LocalExpiration` (10 s) from memory, then up to `Expiration` (60 s) from their own L2 entry (the configured lifetimes, not measurements; a late copy into memory can add up to 10 s, inferred) | Accepted limitation; pinned by `OtherInstance_StaysStaleUntilItsOwnEntryExpires_...` (fake clock) and observed once in the real run (process 2 kept returning 21 quotes while the database held 22) |
| A read routed to another instance is **not guaranteed** to observe the previous instance's write immediately | Same as above |
| **Redis outages do not prevent database operations from succeeding**: reads and writes go to SQL, the failed invalidation is absorbed, L2 reads are skipped (distrust) for 60 s on the instance where the removal failed | Tested (fake L2 failing and hanging; real Redis stop/start; a restart while Redis is down) |
| **Read/write race inside one process** (a load that started before a write stores its old page after the invalidation) is prevented by the per-process generation | Tested (L1 and L2) |
| **Read/write race across instances**: a load on instance B that started before a write on instance A can store an old page under B's key | Accepted limitation: same bound (10 s / 60 s); not tested with two instances |
| **Distrust is lost on restart** (in-memory timestamp) | Harmless for the restarted process: its namespace is new, it cannot read the old lifetime's entries |

Consequences of the epoch: Redis acts as a per-instance spill and recovery cache, not a shared one, so an instance cannot warm another instance's cache and
a restarted instance starts cold. If replicas must see each other's writes within seconds, build the shared version token (or the SQL version row) described under
"Process epoch"; neither is built. Today there is one replica.

## Known limitations

- **Consistency:** see the table above.
- **Slow Redis counts as failed.** An invalidation slower than 250 ms is treated as a failure and distrusts L2 for 60 s (a performance cost, not a correctness one).
- **Outage cost.** A cold read pays the Redis timeouts while Redis is down (0.56 s in the stored run, 0.56–1.35 s in five scratchpad runs, bounded by the 500 ms defaults); no circuit breaker and no automatic L2 bypass. SQL is still used: HybridCache treats a failed L2 read or write as a miss.
- **No cross-instance invalidation and no shared L2.** The generation and the epoch are per process (see "Process epoch"); there is no L1 backplane. Other instances can serve stale pages for up to 10 s (memory) and 60 s (their own Redis entry). Dead lifetimes leave orphaned entries that expire after 60 s.
- **Request tracing in the shared load (inferred, not tested).** From reading the HybridCache 10.11.1 source, the shared factory is queued with
  `ThreadPool.UnsafeQueueUserWorkItem`, which does not flow the `ExecutionContext`. The database query inside a cache miss may therefore not be
  parented to the request's trace or log scope (it also belongs to several requests at once). This is an observability limitation only and
  does not affect correctness. It was neither observed nor tested here; no trace output was inspected.
- **Unexplained library behaviour.** HybridCache 10.11.1 tag invalidation with Redis L2 served stale data in a real process; root cause not found, not reported upstream.
- **Cacheable shape is fixed.** Only sizes 10/20/50/100 and pages up to 20 are cached; other requests go to SQL as before.
- **Metrics scope.** Counters come from the process-wide HybridCache EventSource; they would mix across several caches in one process.
- **CI.** The Redis behaviour is covered by fake-L2 tests plus the manual script; CI has no Redis service. Real-Redis automated tests (Testcontainers) were not added.
- **Flaky test.** `CallerCancellation` (above) fails 9–12 of 20 runs in isolation on both builds; the suite is not reliably green until it is fixed.

## Reproduce

```bash
# tests (same as CI), from the repository root
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
dotnet test QuotesApi.slnx --configuration Release --no-build --blame-hang-timeout 5m --blame-hang-dump-type none
dotnet test QuotesApi/Quotes.Tests.Integration --filter "FullyQualifiedName~QuoteListCacheTests|FullyQualifiedName~QuoteCacheMetricsTests"

# benchmark: build before (git worktree at 5fd61bd) and after into two folders, seed a SQLite file with 5,000 quotes, then
export BIN_BEFORE=... BIN_AFTER=... SEED_DB=... REDIS_CONNECTION=... REDIS_PASSWORD=...
export COUNTERS_TOOL=path/to/dotnet-counters      # optional; count and stampede runs then also report the cache counters
for v in before after-l1 after-redis; do Day21/piece1/benchmark/run.sh $v perf     out/perf1; done   # throughput, latency
for v in before after-l1 after-redis; do Day21/piece1/benchmark/run.sh $v count    out/count/$v; done # DB queries, counters
for v in before after-l1 after-redis; do Day21/piece1/benchmark/run.sh $v stampede out/s1/$v;   done # cold-key stampede
Day21/piece1/benchmark/verify-redis.sh "$PWD/out/verify"   # real Redis (absolute path!): write, stop/start, 70 s of reads, then two processes and restarts; exit 0 = all passed
# corrected-build campaign: Day21/piece1/evidence/epoch-35ebbf65-bench/campaign.sh (needs OUT, WANT_SHA and the variables above); capture-env.sh records binary, git and tree hashes; summarize.py builds summary.md
```

`run.sh` takes a lock, refuses to start if port 5299 is in use, exits non-zero on any failed or incomplete run, and refuses to overwrite a result.
Run one benchmark at a time (use a separate output folder per run). It is written for Git Bash on Windows (`netstat`, `taskkill`, `cygpath`).

## What I learned / what would break this

- A passing in-process test with a fake dependency proves less than it seems: the real defects (tag staleness, stale L2 after an outage) only appeared with a real process and real Redis.
- A "cache hit rate" computed as 1 − SQL/requests hides what each layer does; the library's own events give the real L1, L2 and join counts, and they reconcile exactly with the request count.
- A suite that only ever runs one process cannot find a bug that needs two: the generation collision passed three audits and a real-Redis script until a reviewer asked what happens with two instances on one Redis. Test the sharing, not just the cache.
- A fake that the library silently ignores (`MemoryDistributedCache` as an L2) looks exactly like a passing test. Check that the thing under test was actually exercised.
- Evidence is only as good as the harness: two overlapping benchmarks and a half-written counters file looked like results until they were checked.
- Anything that adds a cacheable shape (new query parameter, new sort order) must either be added to the key or stay uncached.
- Adding another writer of quotes that bypasses `IQuoteRepository` would skip the invalidation.
- Raising `MaxCachedPage` or adding sizes multiplies the keys removed on every write.
