# Day 2 Piece 1: Dependency Injection at depth (correction)

Branch `fix/day2-di-lifetimes` (from `main` at `47ab955`). Original work: PR #2.

## Mentor feedback and actual correction
Feedback: *"Looks not implemented DI."*

DI was implemented (constructor injection, `IClock`, Scoped and Singleton registrations), but the evidence did not show it:
- There was no `Day2/piece1/README.md`.
- PR #2 registered a Transient service (`AddCollectionItemEndpoint`). Later refactors removed that class, so **no Transient registration remained** and the DI test no longer proved all three lifetimes.

Correction: `QuoteCreationService` is now **Transient**, the DI tests assert all three lifetimes, and this README maps requirements to code.

## Why `QuoteCreationService` is a legitimate Transient
- Stateless: its only field is `IQuoteRepository` (`Services/QuoteCreationService.cs:11`). No mutable or cached state.
- One consumer: the create-quote endpoint parameter (`Extensions/QuoteEndpointExtensions.cs:68`), resolved per request from the request scope, so it receives that request's scoped repository.
- A Transient may depend on Scoped services; the reverse (Singleton on Scoped) is the captive dependency. `ValidateScopes` rejects resolving it from the root provider (tested).
- No new abstraction: only the lifetime changed (one line, plus a comment).

## Requirement-to-code mapping
| Requirement | Code |
|---|---|
| Transient | [`InfrastructureExtensions.cs:57`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fix/day2-di-lifetimes/QuotesApi/Extensions/InfrastructureExtensions.cs#L57) `AddTransient<QuoteCreationService>()`; consumer [`QuoteEndpointExtensions.cs:68`](https://github.com/thinkbridge-rnd/thinkschool-Kavin/blob/fix/day2-di-lifetimes/QuotesApi/Extensions/QuoteEndpointExtensions.cs#L68) |
| Scoped | `InfrastructureExtensions.cs:52-54` (`ICollectionService`, `IQuoteRepository`, `ICollectionRepository`); `AuthenticationExtensions.cs:102-104` (`IUserRepository`, `IRefreshTokenRepository`, `RefreshTokenService`); `QuoteDbContext` via `AddDbContext` |
| Singleton | `InfrastructureExtensions.cs:58` (`IClock`); `AuthenticationExtensions.cs:83-85,101` (`IOwnerResolver`, two authorization handlers, `TokenService`) |
| Constructor injection | `CollectionService.cs:25`, `RefreshTokenService.cs:28`, `TokenService.cs:20`, `QuoteCreationService.cs:13`, `QuoteRepository.cs:12` |
| Time only through `IClock` | The only production `DateTimeOffset.UtcNow` is `SystemClock.cs:5` |
| No captive dependencies | Singletons depend only on `IOptions`, `IClock`, `IOwnerResolver`; DI tests use `ValidateScopes=true` |
| No `new HttpClient()` or manual service construction in production | None found in `QuotesApi/` (test code only) |

## Registrations (`InfrastructureExtensions.cs:52-58`)
```csharp
        services.AddScoped<ICollectionService, CollectionService>();
        services.AddScoped<IQuoteRepository, QuoteRepository>();
        services.AddScoped<ICollectionRepository, CollectionRepository>();
        // Transient: stateless (holds only the scoped repository), so a new instance per
        // resolution is cheap and safe. Resolved from the request scope, never the root.
        services.AddTransient<QuoteCreationService>();
        services.AddSingleton<IClock, SystemClock>();
```

## Clock code
`IClock.cs`:
```csharp
namespace QuotesApi.Services;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}
```
`SystemClock.cs`:
```csharp
namespace QuotesApi.Services;

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
```
`Quotes.Tests.Integration/FakeClock.cs:5-37`:
```csharp
internal sealed class FakeClock : IClock
{
    // The test thread moves the clock while server requests read it.
    private readonly Lock _lock = new();
    private DateTimeOffset _utcNow;

    public FakeClock(DateTimeOffset utcNow)
    {
        _utcNow = utcNow;
    }

    public DateTimeOffset UtcNow
    {
        get { lock (_lock) return _utcNow; }
    }

    public void Advance(TimeSpan by)
    {
        lock (_lock) _utcNow += by;
    }
}
```

## DI tests (`Quotes.Tests.Integration/DependencyInjectionTests.cs`)
```csharp
public sealed class DependencyInjectionTests
{
    [Fact]
    public void AddInfrastructure_UsesTheExpectedServiceLifetimes()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        // Since Day 3 piece 3 CollectionService checks the collection owner
        // through IAuthorizationService, which the app registers in AddJwtAuthentication.
        services.AddAuthorizationCore();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();

        // Transient: a new instance on every resolution, even inside one scope.
        var creation = first.ServiceProvider.GetRequiredService<QuoteCreationService>();
        Assert.NotSame(creation, first.ServiceProvider.GetRequiredService<QuoteCreationService>());
        Assert.NotSame(creation, second.ServiceProvider.GetRequiredService<QuoteCreationService>());

        // Scoped: one per request, because it uses the scoped repositories.
        var service = first.ServiceProvider.GetRequiredService<ICollectionService>();
        Assert.IsType<CollectionService>(service);
        Assert.Same(service, first.ServiceProvider.GetRequiredService<ICollectionService>());
        Assert.NotSame(service, second.ServiceProvider.GetRequiredService<ICollectionService>());

        var repository = first.ServiceProvider.GetRequiredService<ICollectionRepository>();
        Assert.Same(repository, first.ServiceProvider.GetRequiredService<ICollectionRepository>());
        Assert.NotSame(repository, second.ServiceProvider.GetRequiredService<ICollectionRepository>());

        var db = first.ServiceProvider.GetRequiredService<QuoteDbContext>();
        Assert.Same(db, first.ServiceProvider.GetRequiredService<QuoteDbContext>());
        Assert.NotSame(db, second.ServiceProvider.GetRequiredService<QuoteDbContext>());

        var clock = Assert.IsType<SystemClock>(provider.GetRequiredService<IClock>());
        Assert.Same(clock, first.ServiceProvider.GetRequiredService<IClock>());
        Assert.Same(clock, second.ServiceProvider.GetRequiredService<IClock>());
    }

    [Fact]
    public void AddInfrastructure_TransientServiceResolvedFromRoot_FailsScopeValidation()
    {
        // Guards ValidateScopes: the transient service depends on a scoped repository,
        // so resolving it outside a request scope must be rejected, not silently captured.
        var provider = BuildProvider();

        Assert.Throws<InvalidOperationException>(
            () => provider.GetRequiredService<QuoteCreationService>());
    }

    [Fact]
    public void AddInfrastructure_FakeClockReplacement_IsSharedSingletonAndDeterministic()
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        services.AddAuthorizationCore();
        services.RemoveAll<IClock>();
        services.AddSingleton<IClock>(clock);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
        using var scope = provider.CreateScope();

        var resolved = scope.ServiceProvider.GetRequiredService<IClock>();
        Assert.Same(clock, resolved);
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), resolved.UtcNow);

        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(new DateTimeOffset(2026, 1, 2, 3, 9, 5, TimeSpan.Zero),
            provider.GetRequiredService<IClock>().UtcNow);
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddInfrastructure(new ConfigurationBuilder().Build());
        services.AddAuthorizationCore();
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }
}
```
Notes: `ValidateScopes` and `ValidateOnBuild` are enabled in every provider; `ValidateOnBuild` fails the build if any registration cannot be constructed. Real endpoint tests use `FakeClock` through `QuotesApiFactory.cs:87,233-234`, and `HostIsolationTests` proves clocks are not shared between hosts.

## Verification (local, Debug build, not CI)
Commands (from `QuotesApi/`):
```bash
dotnet test Quotes.Tests.Integration --filter "FullyQualifiedName~DependencyInjectionTests|FullyQualifiedName~HostIsolationTests|FullyQualifiedName~QuoteCreateQueryCountTests|FullyQualifiedName~CancellationTests"
dotnet test Quotes.Tests.Unit --filter "FullyQualifiedName~QuoteCreationServiceTests"
dotnet test Quotes.Tests.Integration --no-build --filter "FullyQualifiedName~Quote"
```
Actual results:
```text
Passed! - Failed: 0, Passed: 32, Skipped: 0, Total: 32, Duration: 6 s   (DI, host isolation, quote-create query count, cancellation)
Passed! - Failed: 0, Passed: 10, Skipped: 0, Total: 10, Duration: 468 ms (QuoteCreationServiceTests, unit)
Passed! - Failed: 0, Passed: 448, Skipped: 0, Total: 448, Duration: 21 s (integration tests whose name contains "Quote")
```
Mutation check: changing line 57 back to `AddScoped<QuoteCreationService>` made `AddInfrastructure_UsesTheExpectedServiceLifetimes` fail (1 failed, 2 passed); restored afterwards. The full suite was not run for this piece.

## Limitations
- The Transient is one stateless workflow class. A Transient gives no performance benefit here, only a correct lifetime for stateless work.
- The DI tests call `AddInfrastructure` only; the Singleton and Scoped auth registrations (`AuthenticationExtensions.cs`) are covered by the integration host, not by these assertions.
- `HttpResilienceExtensions.cs:99` uses `TimeProvider` (fallback `TimeProvider.System`) beside `IClock`; left unchanged.
