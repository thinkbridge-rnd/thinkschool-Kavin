# Day 2 Piece 2: Async and Cancellation (resubmission with an explicit service layer)

Branch `fix/day2-service-layer` (from `main` at `b30d2c7`). Attempt 1 was commit `bef8eb2` on `day2-async-cancellation`.

## Original requirements
- Every async I/O method takes `CancellationToken` as its last parameter.
- Cancellation flows from the HTTP abort signal through endpoints, services, repositories and EF Core.
- The token is passed to every async I/O call (EF Core, `HttpClient`, `Task.Delay`).
- No needless `Task.Run`, no blocking `.Result` / `.Wait()`, `ConfigureAwait(false)` in library code, no needless async methods.
- Cancellation for the existing Collection endpoints, with an integration test that cancels mid-request and proves the server-side work did not complete (HTTP 499 or an incomplete operation).
- Submission evidence: the cancellation-aware service code and the test.

## Mentor feedback and what was wrong in Attempt 1
Status "Try again": *"haven't found service layer implementation."*

In Attempt 1 the Collection workflows were inline lambdas in `CollectionEndpointExtensions.cs` (GET, create, delete) plus a class called `AddCollectionItemEndpoint` in the same Extensions file (add item). There was no Collection class under `Services/`, so nothing looked like a service layer. The token did reach EF Core, but POST create and DELETE item had no cancellation test, and no test cancelled a write before commit.

## What changed in Attempt 2
| Area | Change |
|---|---|
| Service layer | New [`ICollectionService`](../../QuotesApi/Services/ICollectionService.cs) and [`CollectionService`](../../QuotesApi/Services/CollectionService.cs). All four Collection operations (get, create, add item, remove item) go through it. Registered `AddScoped` in `InfrastructureExtensions`. |
| Endpoints | [`CollectionEndpointExtensions.cs`](../../QuotesApi/Extensions/CollectionEndpointExtensions.cs) now only binds the request, resolves the owner from claims, maps `CollectionItemStatus` to HTTP results and builds the response. Routes, contracts and policies are unchanged. |
| Removed | `AddCollectionItemEndpoint`. Its span (`collections.add_item`), tags, outcomes, ownership check and error tagging moved unchanged into `CollectionService.AddItemAsync`. |
| `ConfigureAwait(false)` | Applied in `CollectionService` and `CollectionRepository` only. |
| Tests | 16 service unit tests, 5 new integration cancellation tests, a write-boundary mode for the command interceptor. |

Unchanged on purpose: the domain (`Collection`), repository logic, authorization policies and handlers, `ExceptionMiddleware` (499 vs 500), telemetry names and tags. The DELETE route still has no span, as before.

## Cancellation propagation
```
HttpContext.RequestAborted  (client disconnects)
  -> endpoint lambda: CancellationToken ct               CollectionEndpointExtensions.cs
  -> ICollectionService.GetByIdAsync / CreateAsync / AddItemAsync / RemoveItemAsync (..., ct)
  -> ICollectionRepository / IQuoteRepository (..., ct)
  -> EF Core SingleOrDefaultAsync(ct) / SaveChangesAsync(ct)
  -> DbCommand (the test interceptor observes this token)
Cancelled -> OperationCanceledException (never swallowed)
          -> ExceptionMiddleware: RequestAborted cancelled => 499, no body; any other OCE => 500
```

Service code (`CollectionService.AddItemAsync`, exact):

```csharp
    public async Task<CollectionItemResult> AddItemAsync(
        int id, int quoteId, ClaimsPrincipal user, CancellationToken ct)
    {
        // A child of the request span; the EF Core command spans below nest under it.
        // Null when no listener samples it, so every use is null-conditional.
        using var activity = TelemetryExtensions.ActivitySource.StartActivity(ActivityName);
        activity?.SetTag(CollectionIdTag, id);
        activity?.SetTag(QuoteIdTag, quoteId);

        try
        {
            var collection = await _collections.GetByIdAsync(id, ct).ConfigureAwait(false);
            if (collection is null)
                return Complete(activity, "collection_not_found", new(CollectionItemStatus.CollectionNotFound));

            // Resource-based check on the loaded collection. Forbidden returns before any write.
            if (!await IsOwnerAsync(user, collection).ConfigureAwait(false))
                return Complete(activity, "forbidden", new(CollectionItemStatus.Forbidden));

            var quote = await _quotes.GetByIdAsync(quoteId, ct).ConfigureAwait(false);
            if (quote is null)
                return Complete(activity, "quote_not_found", new(CollectionItemStatus.QuoteNotFound));

            collection.AddItem(quoteId, _clock.UtcNow);
            await _collections.UpdateAsync(collection, ct).ConfigureAwait(false);

            return Complete(activity, "added", new(CollectionItemStatus.Added, collection));
        }
        catch (Exception ex)
        {
            // The type only: exception messages can include SQL or data values.
            // ExceptionMiddleware still decides the response.
            activity?.SetStatus(ActivityStatusCode.Error);
            activity?.SetTag("error.type", ex.GetType().FullName);
            throw;
        }
    }
```

## The cancellation test (real endpoint, production service, real EF Core)
`CancellationTests.AddCollectionItem_CancellationReachesEfCoreBeforeCommitAndAddsNothing`:

```csharp
    [Fact]
    public async Task AddCollectionItem_CancellationReachesEfCoreBeforeCommitAndAddsNothing()
    {
        var collection = await CreateCollectionAsync();
        var quote = await CreateQuoteAsync();
        using var request = AddItemRequest(collection.Id, quote.Id);

        await CancelRequestAtNextDatabaseWriteAsync(request);

        Assert.Empty((await LoadCollectionAsync(collection.Id)).Items);
    }
```

It uses this helper (`CancellationTests.cs`):

```csharp
    private async Task CancelRequestAtDatabaseCommandAsync(HttpRequestMessage request, bool writesOnly)
    {
        var interceptor = _factory.CommandCancellation;
        interceptor.Arm(writesOnly);
        using var cancellation = new CancellationTokenSource(TestTimeout + TestTimeout);
        var responseTask = Client.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellation.Token);

        try
        {
            await interceptor.Started.WaitAsync(TestTimeout, Ct);
            Assert.True(interceptor.ObservedToken.CanBeCanceled);
            if (writesOnly)
                Assert.Matches(@"^\s*(INSERT|UPDATE|DELETE)[ (]", interceptor.ObservedCommandText.ToUpperInvariant());

            cancellation.Cancel();
            await interceptor.CancellationObserved.WaitAsync(TestTimeout, Ct);

            Assert.True(interceptor.ObservedToken.IsCancellationRequested);
            Assert.False(interceptor.Completed.IsCompleted);
        }
        finally
        {
            cancellation.Cancel();
            interceptor.Disarm();
            // If the token never reached EF Core, the interceptor is still waiting.
            // Release it so the server request ends and the SQLite file can be deleted.
            interceptor.Continue();
            try
            {
                using var response = await responseTask.WaitAsync(TestTimeout);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }
        }
    }
```

How it proves server-side cancellation, not just a client-side exception:
1. A `DbCommandInterceptor` holds the first INSERT/UPDATE/DELETE (`writesOnly`), which EF Core runs inside the `SaveChanges` transaction before commit. `Started` (a `TaskCompletionSource` with `RunContinuationsAsynchronously`) proves the request reached that boundary, and the held SQL text is asserted.
2. The test cancels the client request. `CancellationObserved` is signalled only if the `CancellationToken` that EF Core passed to the command was cancelled on the server. That is the proof that `RequestAborted` reached EF Core.
3. `Completed` must not be set (the command never ran to completion), and the database is read back: the collection has no items.
4. Every wait is bounded (10 s in the test, 30 s in the interceptor), and the `finally` block releases the interceptor so the host and the SQLite file always clean up.

All Collection operations are covered:

| Operation | Read boundary | Pre-commit write boundary |
|---|---|---|
| GET collection | `GetCollection_CancellationReachesEfCore` | none (read only) |
| POST create | none (no read before the write) | `CreateCollection_...BeforeCommitAndSavesNothing` |
| POST add item | `AddCollectionItem_CancellationReachesEfCoreBeforeWrite` | `AddCollectionItem_...BeforeCommitAndAddsNothing` |
| DELETE item | `DeleteCollectionItem_CancellationReachesEfCore` | `DeleteCollectionItem_...BeforeCommitAndKeepsTheItem` |

Also: `CollectionService_HonoursAnAlreadyCancelledTokenAndWritesNothing` (pre-cancelled token on the real service and database), the existing `ExceptionMiddleware` 499/500 tests (unchanged), and 16 mocked-repository unit tests in [`CollectionServiceTests.cs`](../../QuotesApi/Quotes.Tests.Unit/Services/CollectionServiceTests.cs). Those assert that each service method passes the exact token (taken from a `CancellationTokenSource`, so `default` cannot match) to every repository call, that a repository cancellation propagates, and that nothing is written afterwards. They use mocks: they prove forwarding, not EF Core behaviour. The integration tests are the EF Core evidence.

## HTTP 499 versus client-side cancellation
When the client aborts, the connection is gone. `ExceptionMiddleware` sets status 499 (`Client Closed Request`, not an official status) when `RequestAborted` is cancelled, but nobody receives it, so a client-side `OperationCanceledException` says nothing about the server. For that reason the integration tests do not assert 499 over HTTP. The 499 mapping is tested directly on the middleware, and server-side cancellation is proved by the interceptor observing the cancelled token and the command never completing.

## Requirement compliance
| Requirement | Status | Evidence |
|---|---|---|
| Token is the last parameter on async I/O methods | PASS | `ICollectionService`, `ICollectionRepository`, `IQuoteRepository` |
| Flows endpoint -> service -> repository -> EF Core | PASS | diagram above; mutations M1-M4 below |
| Token passed to every async I/O call | PASS | Collection paths use EF Core only; no `HttpClient` or `Task.Delay` on them |
| No unnecessary `Task.Run`, no `.Result` / `.Wait()` | PASS | search of production code is clean |
| `ConfigureAwait(false)` in library code | PASS | `CollectionService`, `CollectionRepository` |
| No unnecessary async methods | PASS | `CollectionService.GetByIdAsync` returns the repository task directly |
| Collection endpoint cancellation | PASS | table above |
| Integration test cancelling mid-request | PASS | tests above |
| Service code and test as evidence | PASS | this README |

## Test evidence (local, Release, SQLite plus the available SQL Server)
| Project | Before (`b30d2c7`) | After |
|---|---|---|
| Tests.Domain | 29 | 29 |
| Quotes.Tests.Unit | 290 | 306 (+16 `CollectionServiceTests`) |
| Quotes.Tests.Integration | 441 | 446 (+5 new cancellation tests) |
| Quotes.Tests.SqlServer | 28 | 28 |
| **Total** | **788 passed** | **809 passed, 0 failed, 0 skipped** |

Build: 0 warnings, 0 errors. No existing test was removed or weakened. Two existing test files were edited for the rename: `TracingTests` reads the same constants from `CollectionService`, and `DependencyInjectionTests` asserts `ICollectionService` is scoped (same instance inside a scope, different across scopes) instead of asserting the old class was transient.

Line coverage (union of all four test projects, excluding migrations and test code): before 1513/1531 = 98.82%, after 1527/1545 = 98.83%. `CollectionService.cs` is 52/52 and `CollectionEndpointExtensions.cs` is 68/68. `CollectionRepository.cs` stays at 30/39 (the unused `DeleteAsync` and the duplicate-key catch), unchanged.

Stability: the 12 `CancellationTests` ran 10 times in a row, 10 of 10 passed.

Negative controls (token propagation broken on purpose, one change at a time, restored from a backup and diffed afterwards):

| Mutation | Result |
|---|---|
| M1 service passes `CancellationToken.None` to `UpdateAsync` | 3 unit and 2 integration write-boundary tests failed |
| M2 service passes `default` to `GetByIdAsync` | 6 or more unit tests and 3 integration tests failed |
| M3 repository calls `SaveChangesAsync()` without the token | 4 integration tests failed |
| M4 GET endpoint passes `CancellationToken.None` | `GetCollection_CancellationReachesEfCore` failed |

## Known limitations
- SQLite (Microsoft.Data.Sqlite) has no real async I/O. EF Core and the provider check the token before each command, but a command already running on SQLite is not reliably interrupted, so the tests hold the command in an interceptor, before it runs. SQL Server can cancel a running query. The existing SQL Server suite (28 tests) passes, but it has no cancellation test of its own; the cancellation tests run on SQLite.
- Cancellation after the commit cannot undo the write: the client may never see a successful response.
- `IAuthorizationService.AuthorizeAsync` has no token overload; the ownership handlers are synchronous.
- `ICollectionRepository.DeleteAsync` is not used by any Collection endpoint (existing, untouched).

## Reproduce
```bash
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx --configuration Release --no-restore
dotnet test QuotesApi/Quotes.Tests.Unit --configuration Release --no-build --filter "FullyQualifiedName~CollectionServiceTests"
dotnet test QuotesApi/Quotes.Tests.Integration --configuration Release --no-build --filter "FullyQualifiedName~CancellationTests"
dotnet test QuotesApi.slnx --configuration Release --no-build --blame-hang-timeout 5m --blame-hang-dump-type none
```
The SQL Server project needs the same environment as CI.
