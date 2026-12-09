# Piece 6 - Integration tests with WebApplicationFactory

## 1. Assessment objective

Provide a dedicated integration test project, `Quotes.Tests.Integration`, that runs the real API in memory through `WebApplicationFactory<Program>` with an isolated SQLite database (in-memory by default) and a controllable `IClock` per test, keeps the rest of the pipeline real (middleware, DI, JwtBearer for both schemes, authorization policies, services, repositories, EF Core migrations), and covers every endpoint's success and failure paths, authentication (401), authorization (403), ProblemDetails/ValidationProblemDetails contracts, migrations and test isolation.

Branch: `day3-integration-testing`, created from `main` at `2e6103e` (after PR #11). Baseline: 454 tests (91 unit, 26 domain, 337 in `QuotesApi.Tests`).

## 2. Integration test project structure

**Decision: rename, do not duplicate.** `QuotesApi.Tests` already was a WebApplicationFactory integration project (337 tests, a per-test host and database, a fake clock, in-memory Entra keys). Creating a second project would have duplicated hundreds of tests or split the same factory across two projects. It was therefore renamed with `git mv` (history preserved) to `Quotes.Tests.Integration`; namespaces changed from `QuotesApi.Tests` to `Quotes.Tests.Integration`.

**Classification.** Three files in it were pure in-memory unit tests (no host, no database, no HTTP). They were moved with `git mv` to `Quotes.Tests.Unit`, assertions unchanged:

| File (before) | After | Test cases | Why it is a unit test |
| --- | --- | --- | --- |
| `QuotesApi.Tests/AuthorizationUnitTests.cs` | `Quotes.Tests.Unit/Authorization/AuthorizationUnitTests.cs` | 36 | `OwnerResolver`, permission mapping and authorization handlers called directly with `ClaimsPrincipal`s |
| `QuotesApi.Tests/CollectionTests.cs` | `Quotes.Tests.Unit/Models/CollectionTests.cs` | 25 | `Collection` domain rules in memory |
| `QuotesApi.Tests/UnvalidatedJwtReaderTests.cs` | `Quotes.Tests.Unit/Services/UnvalidatedJwtReaderTests.cs` | 25 | a static string/JWT parsing helper |

The only code change in the moved files: `CollectionTests.AddItem_StoresQuoteIdAndTimestamp` used the integration project's `FakeClock` merely as a value holder; it now uses an NSubstitute `IClock` returning the same instant (the unit project's convention). The three files keep their original xUnit `Assert` style and names; they were not rewritten to Fluent Assertions/AAA to avoid any risk of weakening them.

`DependencyInjectionTests` stays in the integration project: it builds the application's real service collection (`AddInfrastructure`) and verifies lifetimes, i.e. composition, not a single class. The five `*MigrationTests` stay too: they run real EF migrations against their own SQLite files with their own `DbContext`, without `QuotesApiFactory` (section 5).

```
QuotesApi.slnx
└── QuotesApi/
    ├── QuotesApi.csproj                      DefaultItemExcludes: Quotes.Tests.Integration/**, Tests.Domain/**, Quotes.Tests.Unit/**
    ├── Quotes.Tests.Integration/             renamed from QuotesApi.Tests
    │   ├── Quotes.Tests.Integration.csproj   + FluentAssertions 7.2.2 (already used by the other test projects)
    │   ├── QuotesApiFactory.cs               WebApplicationFactory<Program> (was <QuoteDbContext>); in-memory or file SQLite
    │   ├── FileDatabaseAttribute.cs          NEW: per-test opt-in to file-backed SQLite
    │   ├── FakeClock.cs, TestJwt.cs, CapturingLoggerProvider.cs
    │   ├── HostIsolationTests.cs             NEW (15)
    │   ├── DatabaseMigrationTests.cs         NEW (2)
    │   ├── EndpointContractTests.cs          NEW (10)
    │   ├── QuoteApiTests, CollectionApiTests, AuthApiTests, RefreshTokenApiTests, EntraAuthTests,
    │   │   AuthorizationPolicyTests, CollectionAuthorizationTests, EndpointSecurityTests,
    │   │   CancellationTests, ConfigurationIsolationTests, DependencyInjectionTests
    │   └── QuoteMigrationTests, QuoteOwnerMigrationTests, UserMigrationTests,
    │       RefreshTokenMigrationTests, CollectionOwnerMigrationTests
    ├── Quotes.Tests.Unit/                    + the 3 moved files
    └── Tests.Domain/                         unchanged
```

| Test counts | Before | After |
| --- | --- | --- |
| `Quotes.Tests.Unit` | 91 | 177 (91 + 86 moved) |
| `Tests.Domain` | 26 | 26 |
| `QuotesApi.Tests` → `Quotes.Tests.Integration` | 337 | 278 (337 − 86 moved + 27 new) |
| **Total** | **454** | **481** (+27 new; no test removed) |

The 27 new test cases: 18 in the first commit of this piece (472 total) and 9 database-mode regression tests added with the review corrections (section 15).

Other updates: `QuotesApi.slnx` path, `QuotesApi.csproj` `DefaultItemExcludes`, comments referring to the old name, and the test section of `QuotesApi/README.md`. Earlier assessment READMEs (Day 3 pieces 1 to 5) keep the name `QuotesApi.Tests` as historical evidence; none of them linked into the folder. CI needed no change (section 11).

## 3. WebApplicationFactory explanation

`WebApplicationFactory<TEntryPoint>` (package `Microsoft.AspNetCore.Mvc.Testing` 10.0.15) starts the application's real `Program` in memory on a `TestServer`: the same `WebApplication.CreateBuilder`, service registrations, middleware order (`ExceptionMiddleware`, `UseAuthentication`, `UseAuthorization`), startup migration and endpoint mapping. `CreateClient()` returns an `HttpClient` whose requests go straight into that pipeline without a network socket.

`ConfigureWebHost` lets the tests change only what must differ in a test:

| Overridden | How | Why |
| --- | --- | --- |
| Environment | `UseEnvironment("Testing")` | the Development user seed never runs |
| Configuration | removes User Secrets and unprefixed environment variables, then adds in-memory test settings (issuer, audience, a random per-host signing key, fake Entra tenant) | no developer machine setting can leak in; no secret is stored in the repository |
| `IClock` | `RemoveAll<IClock>()` + `AddSingleton<IClock>(Clock)` | token lifetimes and timestamps are controlled by the test |
| Entra metadata | `PostConfigure<JwtBearerOptions>` with a `StaticConfigurationManager` holding an in-memory RSA key | Entra tokens are validated by the real JwtBearer handler without calling Microsoft |
| `DbContext` | `RemoveAll<IDbContextOptionsConfiguration<QuoteDbContext>>()` + `AddDbContext` with the factory's connection string (a unique named in-memory database, or a unique temporary file when `UseFileDatabase` is set) and test interceptors | isolated database per host |

Everything else is real: there is no fake authentication handler; tests log in through `POST /api/auth/login` or send tokens built by the real JWT library, and authorization runs the real named policies.

`Program` is the API's top-level-statements entry point. The class was switched from `WebApplicationFactory<QuoteDbContext>` to the required `WebApplicationFactory<Program>` without a production change: the ASP.NET Core 10 targeting pack's source generator (`PublicProgramSourceGenerator` in `Microsoft.AspNetCore.App.SourceGenerators.dll`, 10.0.15) emits `public partial class Program { }`, so `Program` is visible to the test assembly.

## 4. The WebApplicationFactory subclass

`QuotesApi/Quotes.Tests.Integration/QuotesApiFactory.cs`, complete up to the end of the `QuotesApiFactory` class (copied from source):

```csharp
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using QuotesApi.Repositories;
using QuotesApi.Services;
using Xunit;
using Xunit.v3;

namespace Quotes.Tests.Integration;

// Program is the API's top-level-statements entry point; the .NET 10 Web SDK makes it public.
internal sealed class QuotesApiFactory : WebApplicationFactory<Program>
{
    public const string Issuer = "quotes-api-tests";
    public const string Audience = "quotes-api-tests-clients";
    public const string TestUserEmail = "tester@example.test";

    // A made-up Entra tenant and API app registration. Not real IDs.
    public const string EntraTenantId = "0d1e2f3a-4b5c-4d6e-8f70-112233445566";
    public const string EntraClientId = "9a8b7c6d-5e4f-4a3b-9c2d-1e0f99887766";
    public const string EntraIssuer = $"https://login.microsoftonline.com/{EntraTenantId}/v2.0";
    public const string EntraKeyId = "test-entra-signing-key";

    // The client app ("azp") that TestJwt.CreateEntra uses by default. Allowed by default.
    public const string EntraClientAppId = "00000000-0000-4000-8000-0000000000bb";

    // Each factory gets its own database, named after a new GUID. In-memory by default;
    // UseFileDatabase switches to a temporary file (see DatabaseConnectionString).
    private readonly string _databaseName = $"quotes-{Guid.NewGuid():N}";
    private readonly string _databasePath = Path.Combine(Path.GetTempPath(), $"Quotes.Tests.Integration-{Guid.NewGuid():N}.db");
    private readonly Lock _keepAliveLock = new();
    private SqliteConnection? _keepAlive;
    private readonly ConcurrentSaveGate _saveGate = new();
    private readonly CommandCancellationInterceptor _commandCancellation = new();
    private readonly ConcurrencyConflictSimulator _concurrencyConflict = new();
    private readonly SemaphoreSlim _testUserLock = new(1, 1);
    private string? _signingKeySetting;
    private bool _testUserCreated;

    // Every factory gets its own random signing key and test password, created at
    // runtime. Nothing secret is stored in the repository.
    public QuotesApiFactory(int signingKeyBytes = 32)
    {
        SigningKey = RandomNumberGenerator.GetBytes(signingKeyBytes);
        _signingKeySetting = Convert.ToBase64String(SigningKey);
    }

    // For classes that create their factory per test: file-backed only when the running
    // test method has [FileDatabase]; every other test gets the in-memory default.
    public static QuotesApiFactory ForCurrentTest()
    {
        var method = (TestContext.Current.TestMethod as IXunitTestMethod)?.Method
            ?? throw new InvalidOperationException("ForCurrentTest must be called while an xUnit test is running.");
        return new QuotesApiFactory { UseFileDatabase = method.IsDefined(typeof(FileDatabaseAttribute), inherit: false) };
    }

    // For startup-validation tests: the exact Jwt:SigningKey value, or null for a missing key.
    public static QuotesApiFactory WithSigningKeySetting(string? value) => new() { _signingKeySetting = value };

    public FakeClock Clock { get; } = new(new DateTimeOffset(2026, 4, 5, 6, 7, 8, TimeSpan.Zero));
    public CommandCancellationInterceptor CommandCancellation => _commandCancellation;
    public byte[] SigningKey { get; }
    public string TestUserPassword { get; } = Convert.ToBase64String(RandomNumberGenerator.GetBytes(24));
    public CapturingLoggerProvider Logs { get; } = new();

    // Stands in for Entra's signing key. Created per factory; the private key
    // never leaves memory.
    public RsaSecurityKey EntraSigningKey { get; } = new(RSA.Create(2048)) { KeyId = EntraKeyId };

    // Entra ID is on by default, so every test (including the Day 2 ones) runs with
    // both schemes active. Set false to test the internal-only configuration.
    public bool EntraEnabled { get; init; } = true;

    // EntraId:AllowedClientIds. Empty means the setting is absent.
    public IReadOnlyList<string> EntraAllowedClientIds { get; init; } = [EntraClientAppId];

    // Replaces individual settings (for example EntraId:* or AuthenticationErrors:*).
    public IReadOnlyDictionary<string, string?> SettingOverrides { get; init; } =
        new Dictionary<string, string?>();

    // Sends every log message, at every level, to Logs.
    public bool CaptureAllLogs { get; init; }

    // False (default): a named, shared-cache in-memory SQLite database that lives as long
    // as this factory. True: a temporary SQLite file, for tests that need file-level
    // behaviour: SQLite's database write lock (SQLITE_BUSY between connections),
    // concurrent writers on separate connections, or deleting the file on dispose.
    public bool UseFileDatabase { get; init; }

    // Every DbContext opens its own connection with this string; none is shared.
    // Pooling=False: a pooled connection would keep an in-memory database alive (and a
    // file open) after the host is disposed.
    public string DatabaseConnectionString => UseFileDatabase
        ? new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false }.ToString()
        : new SqliteConnectionStringBuilder
        {
            DataSource = _databaseName,
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared,
            Pooling = false
        }.ToString();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // A named in-memory database exists only while at least one connection to it is
        // open. Open the keep-alive connection before the host starts, so the database
        // survives between the startup migration and every later request.
        EnsureKeepAliveConnectionOpen();

        // Not Development: the development user seed must never run in tests. User
        // Secrets and environment variables are removed below in every environment.
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            RemoveMachineSpecificSources(config);

            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Jwt:Issuer"] = Issuer,
                ["Jwt:Audience"] = Audience,
                ["Jwt:AccessTokenMinutes"] = "15",
                ["Jwt:SigningKey"] = _signingKeySetting,
                ["EntraId:Enabled"] = EntraEnabled ? "true" : "false",
                ["EntraId:TenantId"] = EntraTenantId,
                ["EntraId:ClientId"] = EntraClientId,
                // Most tests assert the error_description text, so details are on.
                // Tests of the default behaviour override this with "".
                ["AuthenticationErrors:IncludeDetails"] = "true"
            });
            config.AddInMemoryCollection(EntraAllowedClientIds.Select((id, index) =>
                KeyValuePair.Create<string, string?>($"EntraId:AllowedClientIds:{index}", id)));
            config.AddInMemoryCollection(SettingOverrides);
        });

        if (CaptureAllLogs)
        {
            builder.ConfigureLogging(logging => logging
                .AddProvider(Logs)
                .AddFilter<CapturingLoggerProvider>(category: null, LogLevel.Trace));
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);

            // Instead of downloading Entra's metadata and keys over the network, the
            // Entra handler gets them from memory. Runs after JwtBearer's own
            // post-configuration, so it replaces the network-backed manager.
            services.PostConfigure<JwtBearerOptions>(AuthenticationExtensions.EntraIdScheme, options =>
            {
                var metadata = new OpenIdConnectConfiguration { Issuer = EntraIssuer };
                metadata.SigningKeys.Add(EntraSigningKey);
                options.Configuration = metadata;
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata);
            });

            services.RemoveAll<IDbContextOptionsConfiguration<QuoteDbContext>>();
            var connectionString = DatabaseConnectionString;

            services.AddDbContext<QuoteDbContext>(options =>
                options.UseSqlite(connectionString)
                    .AddInterceptors(_saveGate, _commandCancellation, _concurrencyConflict));
        });
    }

    // Tests must not depend on the developer's machine. User Secrets (loaded in the
    // Development environment) and unprefixed environment variables would otherwise
    // add or override settings, such as real EntraId values, that the test values
    // above do not cover. ASPNETCORE_/DOTNET_ host settings are kept.
    public static void RemoveMachineSpecificSources(IConfigurationBuilder config)
    {
        var machineSpecific = config.Sources
            .Where(source => source is JsonConfigurationSource { Path: "secrets.json" }
                || source is EnvironmentVariablesConfigurationSource { Prefix: null or "" })
            .ToList();

        foreach (var source in machineSpecific)
            config.Sources.Remove(source);
    }

    public void CoordinateNextTwoSaves() => _saveGate.Arm();

    // The next SaveChanges fails with DbUpdateConcurrencyException. After the
    // failed transaction rolls back (releasing the write lock), competingWrite runs,
    // standing in for another request that changed the data in between.
    public void SimulateConcurrencyConflictOnNextSave(Func<Task>? competingWrite = null) =>
        _concurrencyConflict.Arm(competingWrite);

    // Starts the server, creates the test user, logs in through the real
    // POST /api/auth/login, and sends the access token on every request. Each
    // request is still checked by the real JwtBearer handler and RequireAuthorization().
    public Task<HttpClient> CreateAuthenticatedClientAsync(CancellationToken ct) =>
        AuthenticateAsync(CreateClient(), ct);

    // For a client whose settings (such as Timeout) must be set before its first request.
    public async Task<HttpClient> AuthenticateAsync(HttpClient client, CancellationToken ct)
    {
        var login = await LoginAsync(client, ct);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", login.AccessToken);
        return client;
    }

    public async Task<LoginResponse> LoginAsync(HttpClient client, CancellationToken ct)
    {
        await EnsureTestUserAsync(ct);

        using var response = await client.PostAsJsonAsync(
            "/api/auth/login", new LoginRequest(TestUserEmail, TestUserPassword), ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new InvalidOperationException($"Test login failed with {(int)response.StatusCode}.");

        return await response.Content.ReadFromJsonAsync<LoginResponse>(ct)
            ?? throw new InvalidOperationException("Test login returned no body.");
    }

    // The owner key that OwnerResolver derives for the test user's internal token.
    public async Task<string> TestUserOwnerIdAsync(CancellationToken ct)
    {
        await EnsureTestUserAsync(ct);
        await using var scope = Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var user = await users.GetByEmailAsync(User.NormalizeEmail(TestUserEmail), ct)
            ?? throw new InvalidOperationException("The test user does not exist.");
        return $"internal:{user.Id}";
    }

    public async Task EnsureTestUserAsync(CancellationToken ct)
    {
        await _testUserLock.WaitAsync(ct);
        try
        {
            if (_testUserCreated)
                return;

            await using var scope = Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();

            // Work factor 4 keeps the tests fast. BCrypt stores the work factor in
            // the hash, so the production login code is the same.
            await users.AddAsync(new User(TestUserEmail, BCrypt.Net.BCrypt.HashPassword(TestUserPassword, 4)), ct);
            _testUserCreated = true;
        }
        finally
        {
            _testUserLock.Release();
        }
    }

    // Called for this factory and again for every host derived with WithWebHostBuilder;
    // they share this factory's database, so the connection is opened only once.
    private void EnsureKeepAliveConnectionOpen()
    {
        if (UseFileDatabase)
            return;

        lock (_keepAliveLock)
        {
            if (_keepAlive is not null)
                return;

            var connection = new SqliteConnection(DatabaseConnectionString);
            connection.Open();
            _keepAlive = connection;
        }
    }

    public override async ValueTask DisposeAsync()
    {
        try
        {
            // Disposes this host and every host derived with WithWebHostBuilder. Also
            // reached when startup failed, because the tests always dispose the factory.
            await base.DisposeAsync();
        }
        finally
        {
            _testUserLock.Dispose();
            EntraSigningKey.Rsa.Dispose();

            // Closing the last connection ends the in-memory database.
            SqliteConnection? keepAlive;
            lock (_keepAliveLock)
            {
                keepAlive = _keepAlive;
                _keepAlive = null;
            }

            if (keepAlive is not null)
                await keepAlive.DisposeAsync();

            if (UseFileDatabase)
                File.Delete(_databasePath);
        }
    }

    private sealed class ConcurrentSaveGate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource _bothReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _armed;
        private int _arrivals;

        public void Arm() => _armed = true;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            // Both requests must reach SaveChanges before either can write.
            if (_armed)
            {
                if (Interlocked.Increment(ref _arrivals) == 2)
                    _bothReady.SetResult();

                await _bothReady.Task.WaitAsync(TimeSpan.FromSeconds(15), cancellationToken);
            }

            return result;
        }
    }
}
```

Supporting test-only types, all in `QuotesApi/Quotes.Tests.Integration/`:

| Type | File | Role |
| --- | --- | --- |
| `FakeClock` | `FakeClock.cs` (section 6) | controllable `IClock` |
| `FileDatabaseAttribute` | `FileDatabaseAttribute.cs` (section 5) | marks a test that needs file-backed SQLite; read by `QuotesApiFactory.ForCurrentTest()` |
| `ConcurrencyConflictSimulator` | `QuotesApiFactory.cs` (after the class) | throws one `DbUpdateConcurrencyException` on demand and runs a competing write after rollback |
| `CommandCancellationInterceptor` | `QuotesApiFactory.cs` (after the class) | pauses one database command so cancellation tests can cancel mid-query (bounded 30 s wait) |
| `CapturingLoggerProvider` | `CapturingLoggerProvider.cs` | captures log messages for the "no secrets in logs" tests |
| `TestJwt` | `TestJwt.cs` | builds internal and Entra-shaped tokens with the real JWT library, signed with the host's keys |

## 5. SQLite configuration and database lifetime

`QuotesApiFactory` has two database modes, selected by `UseFileDatabase` (`DatabaseConnectionString` in section 4):

| | In-memory (default) | File-backed (`UseFileDatabase = true`) |
| --- | --- | --- |
| Connection string | `Data Source=quotes-<guid>;Mode=Memory;Cache=Shared;Pooling=False` | `Data Source=%TEMP%\Quotes.Tests.Integration-<guid>.db;Pooling=False` |
| Used by | every `QuotesApiFactory` test except the five below | 4 locking/concurrency tests and 1 file-cleanup test |
| Lifetime | from the keep-alive connection opened in `ConfigureWebHost` (before startup migrates) until `DisposeAsync` closes it | created at startup; deleted in `DisposeAsync` |
| Schema | real `Database.MigrateAsync` at startup | real `Database.MigrateAsync` at startup |

**Why a named, shared-cache database.** A plain `:memory:` database is private to one connection. EF Core opens and closes a connection for each `DbContext` (each request scope), so every request would see an empty database. `Mode=Memory;Cache=Shared` with a name lets every connection that uses the same name reach the same in-memory database, so each `DbContext` opens its own connection (as in production) and none is shared between contexts. The name contains a new GUID per factory, so two factories, even in parallel, never meet.

**Why the keep-alive connection.** SQLite destroys a named in-memory database when its last connection closes, which would happen between the startup migration and the first request. The factory opens one extra connection before the host starts and keeps it until the factory is disposed. Removing it made 193 of 278 integration tests fail (tables missing). `Pooling=False` matters for the same reason in reverse: a pooled connection would keep the database alive after disposal. Disposal runs in a `finally` block, so the keep-alive is closed even when startup fails; hosts derived with `WithWebHostBuilder` call the same `ConfigureWebHost` and share the factory's database and keep-alive (opened once).

**Why five tests use a file.** A shared-cache database uses table-level locks and reports conflicts as `SQLITE_LOCKED` (6); production runs on a SQLite file, which uses one database write lock and reports `SQLITE_BUSY` (5). In in-memory mode, `WriteTransaction_HoldsTheSqliteWriteLockBeforeTheTokenIsRead` failed with `Expected: 5, Actual: 6`. Tests whose purpose is production locking behaviour therefore opt in, one test at a time:

| Test | Reason |
| --- | --- |
| `RefreshTokenApiTests.WriteTransaction_HoldsTheSqliteWriteLockBeforeTheTokenIsRead` | asserts SQLite's database write lock (`SQLITE_BUSY`) between connections |
| `RefreshTokenApiTests.ConcurrentRefreshes_WithTheSameToken_OneSucceedsOneDetectsReuseAndNoActiveTokenRemains` | concurrent requests on separate connections, serialised by the write lock |
| `CollectionApiTests.SimultaneousAddsOfSameQuote_ReturnConflictAndSaveOneItem` | same |
| `CollectionApiTests.ConcurrentRequests_CannotAddMoreThanFiftyItems` | same |
| `HostIsolationTests.FileDatabase_EachHost_UsesItsOwnFileAndDeletesItOnDispose` | verifies file creation and deletion (sets `UseFileDatabase = true` directly) |

The three concurrency tests also passed in in-memory mode during the first trial run; they were opted in because only the file database reproduces production's locking, so a pass in shared-cache mode would not prove the production behaviour.

The opt-in is an attribute with a required reason; the two affected classes create their per-test factory with `QuotesApiFactory.ForCurrentTest()`, which reads the attribute from the running xUnit test method:

```csharp
namespace Quotes.Tests.Integration;

// Opts one test into QuotesApiFactory's file-backed SQLite database. Use it only when
// the test depends on file-level behaviour that a shared-cache in-memory database does
// not have: SQLite's database write lock between connections (SQLITE_BUSY), which
// production uses, or deleting the database file. The reason is required so every
// opt-in documents itself.
[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
internal sealed class FileDatabaseAttribute(string reason) : Attribute
{
    public string Reason { get; } = reason;
}
```

```csharp
[Fact]
[FileDatabase("Asserts SQLite's database write lock between connections (SQLITE_BUSY), as in production; a shared-cache in-memory database uses table locks (SQLITE_LOCKED).")]
public async Task WriteTransaction_HoldsTheSqliteWriteLockBeforeTheTokenIsRead()
{
    await using var scope = _factory.Services.CreateAsyncScope();
    var repository = scope.ServiceProvider.GetRequiredService<IRefreshTokenRepository>();
    var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();

    await using (var transaction = await repository.BeginWriteTransactionAsync(Ct))
    {
        // Nothing has been read or written yet, but another connection already
        // cannot start writing: BEGIN IMMEDIATE took the lock.
        var busy = Assert.Throws<SqliteException>(() => TryBeginWrite(db.Database.GetConnectionString()!));
        Assert.Equal(5, busy.SqliteErrorCode); // SQLITE_BUSY

        await transaction.RollbackAsync(Ct);
    }

    TryBeginWrite(db.Database.GetConnectionString()!); // free again after rollback
}
```

**Independent migration upgrade tests.** `QuoteMigrationTests`, `QuoteOwnerMigrationTests`, `UserMigrationTests`, `RefreshTokenMigrationTests` and `CollectionOwnerMigrationTests` do not use `QuotesApiFactory`. Each creates its own `QuoteDbContext` on its own temporary SQLite file, migrates it to an older migration, inserts legacy rows through a second connection and upgrades it. They were not changed.

**Migrations are real in both modes.** The API's startup calls `Database.MigrateAsync`; there is no `EnsureCreated`. `DatabaseMigrationTests` checks that the applied migrations equal every migration in the assembly (at least one, none pending) and that the application tables, `__EFMigrationsHistory` and `__EFMigrationsLock` (created only by the migrator) exist.

**No leftovers.** After the verification runs (section 10), no `Quotes.Tests.Integration-*.db` file and no `quotes-*` file existed in `%TEMP%` or the working directories.

## 6. Fake IClock configuration

```csharp
using QuotesApi.Services;

namespace Quotes.Tests.Integration;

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

Each `QuotesApiFactory` owns one `FakeClock` starting at 2026-04-05 06:07:08 UTC and registers that instance as the `IClock` singleton. The same instance is used by `TokenService` (iat/nbf/exp), `JwtLifetimeValidator` (both JwtBearer schemes), `RefreshTokenService` and the collection endpoints (`AddedAt`). Tests move time with `factory.Clock.Advance(...)`; no test sleeps or waits for real time. The clock is per host, so advancing it in one test cannot affect another (verified in section 8).

## 7. Endpoint coverage matrix

All 11 endpoints mapped in `Program.cs` (`MapQuoteEndpoints`, `MapCollectionEndpoints`, `MapAuthEndpoints`). "New" marks tests added in this piece; the rest existed and were kept.

| Endpoint | Auth | Success | Validation / ProblemDetails | 401 | 403 | 404 / other |
| --- | --- | --- | --- | --- | --- | --- |
| `GET /api/quotes` | public | `QuoteApiTests.Pagination_SkipsDeletedQuotesBeforePaging`, `CollectionApiTests.ExistingQuoteEndpoints_CanCreateListGetAndDeleteQuote`, **new** `EndpointContractTests.GetQuotes_ValidPaginationBoundaries_Returns200` (3) | **new** `GetQuotes_InvalidPagination_Returns400ValidationProblemDetails` (5); `MalformedRequests_InDevelopment_ReturnBadRequest` (`page=abc`) | n/a (`AuthApiTests.GetEndpoints_WithoutToken_StayPublic`) | n/a | `CancellationTests.GetQuotes_CancellationReachesEfCore` |
| `GET /api/quotes/{id}` | public | `QuoteApiTests.QuoteJson_KeepsTheOriginalIdAuthorTextShape` | n/a | n/a | n/a | **new** `GetQuoteById_IdThatNeverExisted_Returns404`; deleted quote → 404 (`Delete_HidesQuoteButKeepsRow_…`) |
| `POST /api/quotes` | `can-edit-quotes` | `Post_ValidQuote_Returns201WithTrimmedQuoteAndLocation`, `Post_MaximumLengths_Returns201`, Entra and internal creators | `Post_MissingValues_Returns400ValidationProblem`, `Post_TooLongAuthorAndText_Returns400WithBothLengthErrors` (both check nothing is saved) | `CreateQuote_WithoutToken_Returns401WithBearerChallengeAndSavesNothing`, expired/invalid token tests | `CanEdit_InternalTokenWithoutThePermissionClaim_Returns403`, `…AnotherPermissionValue_Returns403` | owner in body ignored |
| `DELETE /api/quotes/{id}` | `can-edit-quotes` + `can-delete-own-quote` | `Owner_InternalUser_CanDeleteOwnQuote`, `Owner_EntraUser_…` | n/a | `DeleteQuote_WithoutToken_Returns401AndKeepsTheQuote` | `NonOwner_AnotherInternalUser_Gets403_AndTheQuoteIsUnchanged`, `OwnerWithoutTheEditPermission_Gets403…` | `MissingQuote_Returns404`, `AlreadyDeletedQuote_Returns404_…` |
| `GET /api/collections/{id}` | public | `CreateCollection_ReturnsLocationThatCanBeRead` | n/a | n/a | n/a | `GetMissingCollection_ReturnsNotFound`; legacy collection readable |
| `POST /api/collections` | `can-edit-quotes` | `InternalOwner_CreatesCollection_…`, `EntraOwner_…` | `CreateCollection_WithInvalidName_ReturnsBadRequest` | `Anonymous_EveryCollectionMutation_Returns401_AndChangesNothing` | `WithoutTheEditPermission_EveryCollectionMutation_Returns403_AndChangesNothing` | `EntraTokenWithoutOid_Returns401_OnCreate` |
| `POST /api/collections/{id}/items` | `can-edit-quotes` + `can-modify-own-collection` | `AddQuote_ReturnsUpdatedCollection`, `AddQuote_PersistsTheInjectedClockTimestamp` | `AddDuplicateQuote_ReturnsProblemDetailsAndDoesNotChangeSavedItems`, 50-item limit, `SimultaneousAddsOfSameQuote_ReturnConflictAndSaveOneItem` | (same as above) | `NonOwner_…_Gets403_AndTheCollectionIsUnchanged` | `AddQuote_ToMissingCollection_ReturnsNotFound`, `AddMissingQuote_ReturnsNotFound`, deleted quote → 404, 500 for unrelated constraint failures |
| `DELETE /api/collections/{id}/items/{quoteId}` | same | `RemoveQuote_ReturnsNoContentThenNotFoundAfterRemoval` | n/a | (same as above) | (same as above) | missing item → 404 |
| `POST /api/auth/login` | anonymous | `Login_WithValidCredentials_ReturnsOnlyTheThreeFieldsAndAnHs256Token` | `Login_MissingEmailOrPassword_Returns400`, `Login_PasswordLimitIsCountedInUtf8BytesNotCharacters` | `Login_WrongPasswordAndUnknownEmail_ReturnTheSameResponse` (ProblemDetails) | n/a | logs contain no secrets |
| `POST /api/auth/refresh` | anonymous (refresh token is the credential) | `Refresh_WithValidToken_ReturnsANewWorkingTokenPair`, rotation | `RefreshAndLogout_WithoutAToken_Return400` | unknown/expired/reused token → 401 ProblemDetails; **new** `HostIsolationTests.Tokens_IssuedByOneHost_AreRejectedByAnotherHost` | n/a | reuse detection and family revocation (5 tests), concurrency (4 tests) |
| `POST /api/auth/logout` | anonymous | `Logout_RevokesTheRefreshTokenAndIsRepeatable` | `RefreshAndLogout_WithoutAToken_Return400`, **new** `Logout_MissingRefreshToken_Returns400ValidationProblemDetails` | n/a (idempotent 204) | n/a | access tokens already issued stay valid until expiry |

Cross-cutting: `EndpointSecurityTests` checks from endpoint metadata that every mutating endpoint requires a named policy and an authenticated user; `EntraAuthTests` (97 test cases) covers the Entra scheme; **new** `DatabaseMigrationTests` covers migrations applied at startup (in-memory database).

**Gaps found and filled:** the pagination ValidationProblemDetails (only `page=abc` binding failure was tested), 404 for an id that never existed, the ValidationProblemDetails body of logout, migrations applied by the host (earlier migration tests drive EF directly, not through the host), and explicit isolation proofs.

## 8. Test isolation strategy

- **One host, one database, one clock per test.** xUnit creates a new instance of the test class for every test. Each existing integration class holds a `private readonly QuotesApiFactory _factory` field (`new()`, or `QuotesApiFactory.ForCurrentTest()` in `RefreshTokenApiTests` and `CollectionApiTests`) and disposes it in `IAsyncLifetime.DisposeAsync`; the new classes create their factories inside each test with `await using`. The project has no `IClassFixture`, `ICollectionFixture` or static factory, so no host or database is shared between tests.
- **Fresh `HttpClient` per test** from `CreateClient()` / `CreateAuthenticatedClientAsync`. Tests that need several callers (owner and non-owner, concurrent refreshes) create several clients inside one test.
- **One database per factory:** a GUID-named in-memory database (or temporary file); every `DbContext` opens its own connection to it, and it ends when the factory is disposed.
- **Per-host secrets:** a random signing key and test password per factory, so a token from one host is useless in another.
- **Parallel by default:** xUnit runs test classes in parallel; the suite relies on that, and the isolation tests prove it is safe.

Isolation verification (`HostIsolationTests`, new; 15 tests):

| Test | Proves |
| --- | --- |
| `CreatedQuote_InOneHost_IsNotVisibleInAnotherHost` | data created in one host is invisible in another |
| `FakeClock_AdvancedInOneHost_DoesNotMoveAnotherHostsClock` | clock changes do not leak |
| `Tokens_IssuedByOneHost_AreRejectedByAnotherHost` | authentication state (keys, users, refresh tokens) is per host |
| `FreshClient_FromTheSameHost_HasNoAuthenticationButSeesTheHostsData` | each client starts unauthenticated; database state belongs to the host |
| `ParallelHosts_CreatingQuotesConcurrently_EachSeeOnlyTheirOwnData` | six hosts writing at the same time see only their own rows |
| `InMemoryDatabase_DefaultFactory_UsesANamedSharedCacheMemoryDatabase` | default factories really use in-memory SQLite: `Mode=Memory`, `Cache=Shared`, `Pooling=False`, a `quotes-<guid>` name, SQLite reports no file, and no such file exists |
| `InMemoryDatabase_TwoFactories_HaveDifferentDatabaseNames` | unique database name per factory |
| `InMemoryDatabase_DataWrittenByOneRequest_IsReadByLaterRequests` | data persists across requests within one host |
| `InMemoryDatabase_SeparateDbContextsInOneHost_UseOwnConnectionsToTheSameDatabase` | two `DbContext`s have different connections and see the same data |
| `InMemoryDatabase_AfterTheHostAndAllConnectionsAreDisposed_NoLongerExists` | the database ends with the factory (reopening the name gives an empty database) |
| `InMemoryDatabase_HostDerivedWithWebHostBuilder_SharesTheFactorysDatabase` | derived hosts keep working on the factory's database |
| `InMemoryDatabase_StartupFails_KeepAliveConnectionIsClosedOnDispose` | the keep-alive held the database open during a failed startup and is closed on dispose |
| `ForCurrentTest_TestWithFileDatabaseAttribute_CreatesAFileBackedFactory` | the per-test opt-in selects file mode |
| `ForCurrentTest_TestWithoutFileDatabaseAttribute_CreatesAnInMemoryFactory` | tests without the attribute get in-memory mode |
| `FileDatabase_EachHost_UsesItsOwnFileAndDeletesItOnDispose` | explicit file mode: separate files, deleted on dispose (renamed from `SqliteDatabase_EachHost_…`; assertions unchanged) |

To show these tests can fail, the factory was temporarily broken (then restored each time):

| Broken factory | Result |
| --- | --- |
| one database **file** shared by all hosts (`static` path; first commit, file mode default) | 5 of 6 isolation tests failed |
| one **clock** shared by all hosts (first commit) | the clock test failed |
| one **in-memory database name** shared by all hosts (`static` name) | 5 of 15 isolation tests failed |
| **no keep-alive connection** | 193 of 278 integration tests failed |

Repeated runs of the integration project after the review corrections (xUnit console runner, same build): **19 runs, all 278 passed, 0 failed, 0 skipped.** Runner times: 16.533, 16.547, 16.772, **92.573**, 17.163 s (first five); then 18.422, 16.370, 16.472, 16.796, 16.390, 16.264, 17.152, 16.800, 17.656, 16.810, 16.387, 16.097, 16.377, 16.129 s, recorded with per-test timings, where the slowest single test was always `AuthApiTests.Logs_NeverContainPasswordsHashesSigningKeyOrTokens` at 3.2 to 4.5 s. The 92.573 s run passed, but its cause is **not known**: it was the only slow run, and it did not reproduce in the 14 runs recorded with per-test timings.

The isolation test that moves the clock (copied from source):

```csharp
[Fact]
public async Task FakeClock_AdvancedInOneHost_DoesNotMoveAnotherHostsClock()
{
    // Arrange: both hosts issue a 15-minute access token at the same fake instant
    await using var advanced = new QuotesApiFactory();
    await using var untouched = new QuotesApiFactory();
    using var advancedClient = await advanced.CreateAuthenticatedClientAsync(Ct);
    using var untouchedClient = await untouched.CreateAuthenticatedClientAsync(Ct);
    var untouchedStart = untouched.Clock.UtcNow;

    // Act
    advanced.Clock.Advance(TimeSpan.FromMinutes(15));
    using var expired = await advancedClient.PostAsJsonAsync(
        "/api/quotes", new CreateQuoteRequest("Ada", "After expiry."), Ct);
    using var stillValid = await untouchedClient.PostAsJsonAsync(
        "/api/quotes", new CreateQuoteRequest("Ada", "Same instant as before."), Ct);

    // Assert
    expired.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    stillValid.StatusCode.Should().Be(HttpStatusCode.Created);
    untouched.Clock.UtcNow.Should().Be(untouchedStart);
    advanced.Clock.UtcNow.Should().Be(untouchedStart.AddMinutes(15));
}
```

## 9. Two integration tests from the source

### Happy path: create a quote through the real pipeline (`QuoteApiTests`, existing)

The class creates its own host for each test and logs in through the real login endpoint before the test runs:

```csharp
public sealed class QuoteApiTests : IAsyncLifetime
{
    private readonly QuotesApiFactory _factory = new();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Logs in through the real POST /api/auth/login before each test. Requests
    // still pass through the real JwtBearer handler and RequireAuthorization().
    public async ValueTask InitializeAsync() =>
        _client = await _factory.CreateAuthenticatedClientAsync(Ct);
```

```csharp
[Fact]
public async Task Post_ValidQuote_Returns201WithTrimmedQuoteAndLocation()
{
    using var response = await Client.PostAsJsonAsync(
        "/api/quotes", new CreateQuoteRequest("  Ada ", " Small steps count. "), Ct);

    Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    var quote = await ReadJsonAsync<QuoteResponse>(response);
    Assert.True(quote.Id > 0);
    Assert.Equal("Ada", quote.Author);
    Assert.Equal("Small steps count.", quote.Text);
    Assert.Equal($"/api/quotes/{quote.Id}", response.Headers.Location?.OriginalString);
}
```

```csharp
public async ValueTask DisposeAsync()
{
    _client?.Dispose();
    await _factory.DisposeAsync();
}
```

### Error path: ValidationProblemDetails (`EndpointContractTests`, new)

```csharp
[Theory]
[InlineData("page=0")]
[InlineData("size=0")]
[InlineData("size=101")]
[InlineData("page=-1&size=10")]
[InlineData("page=2147483647&size=100")] // the offset would overflow int
public async Task GetQuotes_InvalidPagination_Returns400ValidationProblemDetails(string query)
{
    // Arrange
    await using var factory = new QuotesApiFactory();
    using var client = factory.CreateClient();

    // Act
    using var response = await client.GetAsync($"/api/quotes?{query}", Ct);

    // Assert
    response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
    var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
    problem!.Status.Should().Be(400);
    problem.Title.Should().Be("One or more validation errors occurred.");
    problem.Errors.Should().ContainKey("pagination")
        .WhoseValue.Should().Equal("Invalid page or size. Size must be between 1 and 100.");
}
```

## 10. Dedicated integration test run

2026-12-09, .NET SDK 10.0.404, Windows 11, from the repository root:

```
dotnet restore QuotesApi.slnx
dotnet build QuotesApi.slnx -c Release --no-restore
    Build succeeded.
        0 Warning(s)
        0 Error(s)
    Time Elapsed 00:00:02.27

dotnet test QuotesApi/Quotes.Tests.Integration/Quotes.Tests.Integration.csproj -c Release --no-build
    Test run for C:\Users\Kavin\thinkschool-kavin\QuotesApi\Quotes.Tests.Integration\bin\Release\net10.0\Quotes.Tests.Integration.dll (.NETCoreApp,Version=v10.0)
    A total of 1 test files matched the specified pattern.
    Passed!  - Failed:     0, Passed:   278, Skipped:     0, Total:   278, Duration: 17 s - Quotes.Tests.Integration.dll (net10.0)
```

| Measure | Value |
| --- | --- |
| Total | 278 |
| Passed | 278 |
| Failed | 0 |
| Skipped | 0 |
| Test execution duration (reported by the runner) | 17 s |
| Overall command duration (wall clock, measured around `dotnet test`) | 22.25 s |

New classes alone (xUnit runner, `-class`): `HostIsolationTests` 15, `DatabaseMigrationTests` 2, `EndpointContractTests` 10.

## 11. Complete solution test results

Same day, with the CI workflow's test command:

```
dotnet test QuotesApi.slnx --configuration Release --no-build --logger "trx;LogFilePrefix=test-results" --results-directory <temp> --blame-hang-timeout 5m --blame-hang-dump-type none
    Passed!  - Failed: 0, Passed: 177, Skipped: 0, Total: 177, Duration: 349 ms - Quotes.Tests.Unit.dll (net10.0)
    Passed!  - Failed: 0, Passed:  26, Skipped: 0, Total:  26, Duration: 1 s    - Tests.Domain.dll (net10.0)
    Passed!  - Failed: 0, Passed: 278, Skipped: 0, Total: 278, Duration: 17 s   - Quotes.Tests.Integration.dll (net10.0)
```

**481 tests, all passed** (exit code 0, 21.82 s wall clock, three TRX files). The baseline of 454 is preserved: the 86 moved test cases now run in `Quotes.Tests.Unit`, and 27 new integration test cases were added (18 in the first commit, 9 with the review corrections).

**CI.** `.github/workflows/ci.yml` runs `dotnet test QuotesApi.slnx`; the renamed project is listed in `QuotesApi.slnx`, and the same command locally discovered all three test projects (one TRX per project). The workflow was not changed. It has **not yet run on GitHub** for this branch (not pushed).

## 12. What did I learn?

- **`WebApplicationFactory` tests the composition, not just the code.** Middleware order, policy registration, model binding and the startup migration only exist when the real `Program` runs; unit tests cannot see a missing `RequireAuthorization` or a migration that was never applied.
- **Override the minimum.** Replacing only the database, the clock, the configuration sources and Entra's metadata keeps the tests honest: authentication is the real JwtBearer handler, not a fake one that always succeeds.
- **Isolation must be proven, not assumed.** Making the database path `static` broke 5 tests at once; without the isolation tests, such a change could have produced intermittent failures depending on test order.
- **In-memory SQLite needs care.** A named shared-cache database plus a keep-alive connection makes it work with EF Core's connection-per-context model, and it cut the integration run from about 29 s to about 17 s. But shared-cache locking (`SQLITE_LOCKED`, table locks) is not file locking (`SQLITE_BUSY`, one write lock), so tests about production locking still need a file.
- **Classify by behaviour, not by folder.** About a quarter of the old project's test cases (86 of 337) never started a host; moving them made the integration project's purpose and timing clearer without losing coverage.
- **Check the framework, not memory.** `WebApplicationFactory<Program>` worked without `public partial class Program;` because ASP.NET Core 10 generates it; this was confirmed in the targeting pack before relying on it.

## 13. What would break this?

| Change | Effect |
| --- | --- |
| A shared `IClassFixture<QuotesApiFactory>` or a static factory | tests share one database and clock; order-dependent failures (the isolation tests fail) |
| A fixed database name or file name | parallel tests share data (the isolation tests fail) |
| Removing the keep-alive connection | the in-memory database disappears after the startup migration (193 tests failed) |
| `Pooling = true` or `Cache = Private` | pooled connections keep databases alive after disposal or files open; a private cache gives each `DbContext` an empty database |
| Removing `[FileDatabase]` from a locking test | it runs on shared-cache locking and no longer proves production behaviour (`WriteTransaction_…` fails with `SQLITE_LOCKED`) |
| Replacing the startup `MigrateAsync` with `EnsureCreated` | `DatabaseMigrationTests` fail; migrations would no longer be tested |
| Calling `DateTime.UtcNow` in a service instead of `IClock` | expiry tests become time-dependent or fail |
| Registering a fake authentication handler | 401/403 tests no longer test the real JwtBearer and policies |
| Removing `RemoveMachineSpecificSources` | a developer's User Secrets or environment variables could change test results (`ConfigurationIsolationTests` fail) |
| Removing the in-memory Entra `ConfigurationManager` | Entra tests would try to reach login.microsoftonline.com |
| Removing the project from `QuotesApi.slnx` or `DefaultItemExcludes` | CI stops running it, or the API project tries to compile the tests |
| Changing an endpoint's route, status code or ProblemDetails shape | the matching contract tests fail (intended) |

## 14. Known limitations

- **SQLite, not the production database engine.** Behaviour specific to another engine (SQL Server, PostgreSQL) is not tested; that is the subject of the next assessment (Testcontainers), deliberately not started here.
- **Shared-cache semantics differ from a file.** Ordinary tests run on shared-cache in-memory SQLite (table-level locks, `SQLITE_LOCKED`); production uses a file. Tests that depend on locking opt into file mode, but a new concurrency test must remember to opt in.
- **Temporary files for five tests.** File-mode tests write a small SQLite file to `%TEMP%`; a process killed mid-run can leave one behind (one old `QuotesApi.Tests-*.db` from before the rename is still in `%TEMP%`; it was not created by these runs).
- **One unexplained slow run.** One of 19 repeated runs took 92.6 s instead of about 17 s, while passing; it did not reproduce in 14 runs with per-test timings (section 8).
- **Mixed assertion styles.** Existing integration tests and the three moved unit-test files use xUnit `Assert` without AAA comments; the 27 new tests use Fluent Assertions and Arrange/Act/Assert. Converting the older tests was left out to avoid weakening them (review finding L3, accepted as low priority).
- **Entra is simulated.** The real JwtBearer handler validates Entra-shaped tokens against an in-memory key; Microsoft's live metadata and key rotation are not exercised.
- **Cost of real hosts.** A host per test keeps isolation simple but makes the integration project about 16 to 18 s, against under 0.5 s for the unit project.
- **CI has not run this branch on GitHub yet** (not pushed).

## 15. Review corrections

Independent verification of `852f948` (reported by the reviewer): Release build succeeded in 10.6 s; 269/269 integration tests passed (26 s execution, 30.372 s command); 472/472 complete solution tests passed; no failures or skips; working tree clean. Copilot review verdict: **CONDITIONAL PASS**.

| Finding | Correction |
| --- | --- |
| H1: in-memory SQLite required | `QuotesApiFactory` now uses a named shared-cache in-memory database by default, with a keep-alive connection opened before startup and closed in `DisposeAsync` (also after a failed startup); every `DbContext` opens its own connection from the connection string. `UseFileDatabase` keeps the previous temporary-file mode, used by four locking/concurrency tests (per-test `[FileDatabase]` attribute) and the file-cleanup test (section 5). Real `MigrateAsync`, fake clock, real authentication and configuration isolation are unchanged. |
| Isolation verification | 9 regression tests added to `HostIsolationTests` (section 8); the file-cleanup test was renamed `FileDatabase_…` and opts into file mode, assertions unchanged. |
| L1: documentation | This README (sections 2 to 5, 8, 10 to 15) and `QuotesApi/README.md` describe both modes, the keep-alive, the shared cache, isolation, and the independent migration tests. Code samples are regenerated from source. |
| L2: brittle migration assertions | `DatabaseMigrationTests` no longer hard-codes 7 migrations or the last name; it still checks that applied migrations equal all assembly migrations, that there is at least one, that none is pending, and the expected tables and history. |
| L3: moved unit test formatting | Accepted as low priority; the 86 moved test cases are unchanged. |

No production code changed; parallel execution, assertions and timeouts are unchanged.
