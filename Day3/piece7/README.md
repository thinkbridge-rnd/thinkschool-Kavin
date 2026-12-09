# Piece 7 - Real SQL Server in CI with Testcontainers

## 1. Assessment objective

Run the API's integration tests against a **real SQL Server 2022**, not only SQLite:

- start the server in a container with Testcontainers, from an asynchronous fixture;
- point `WebApplicationFactory` at it and apply the real EF Core migrations on startup;
- give every test its own data and database, and remove the container afterwards;
- run these tests in GitHub Actions.

Docker is not installed on my Windows laptop (a deliberate decision for now). So the SQL Server tests are **compiled locally and executed only in CI**. This README keeps the two kinds of evidence apart: local results are in section 11, and CI results (section 12) stay **PENDING** until a real run exists.

## 2. Implementation summary

The existing migrations could not simply be pointed at SQL Server. They use SQLite types (`INTEGER`, `TEXT`, `Sqlite:Autoincrement`) and a hand-written table rebuild with `PRAGMA foreign_keys`. So the API now supports a second provider, and SQLite stays the default.

| Area | Change |
| --- | --- |
| Provider selection | `Database:Provider` = `Sqlite` (default when absent) or `SqlServer`; any other value stops startup |
| SQL Server migrations | `SqlServerQuoteDbContext` (same model) with its own migration set and snapshot in `Migrations/SqlServer/`, generated from the current model |
| Duplicate collection item race | `CollectionRepository` now also maps SQL Server error 2627 to the existing 409 conflict, and nothing else |
| Refresh-token transaction | Behaviour unchanged; the comments now describe both providers correctly |
| Tests | New project `Quotes.Tests.SqlServer` (16 tests). Plus 11 Docker-free provider-registration tests in `Quotes.Tests.Integration` |
| CI | The existing job runs the three Docker-free projects explicitly. A new `sqlserver-integration` job runs the SQL Server tests |

Package added: `Microsoft.EntityFrameworkCore.SqlServer` (`10.0.*`, the same floating version as the other EF Core packages, so all resolve to 10.0.16). Test-only: `Testcontainers.MsSql` 4.17.0 (latest stable on nuget.org on 2026-12-09, MIT licence).

## 3. Provider selection

`QuotesApi/Extensions/InfrastructureExtensions.cs`:

```csharp
var connectionString = configuration.GetConnectionString("DefaultConnection");

// Database:Provider is absent in appsettings.json, so SQLite stays the default.
// A misspelt value stops startup instead of silently falling back to SQLite.
var provider = configuration[ProviderSetting];
if (string.IsNullOrWhiteSpace(provider) ||
    string.Equals(provider, SqliteProvider, StringComparison.OrdinalIgnoreCase))
{
    services.AddDbContext<QuoteDbContext>(options =>
        options.UseSqlite(connectionString ?? "Data Source=quotes.db"));
}
else if (string.Equals(provider, SqlServerProvider, StringComparison.OrdinalIgnoreCase))
{
    // No fallback: a SQLite file name is not a SQL Server connection string.
    if (string.IsNullOrWhiteSpace(connectionString))
        throw new InvalidOperationException(
            $"ConnectionStrings:DefaultConnection is required when {ProviderSetting} is {SqlServerProvider}.");

    // Repositories depend on QuoteDbContext; SqlServerQuoteDbContext supplies the
    // SQL Server migrations. No EnableRetryOnFailure: the retrying execution
    // strategy rejects the explicit transactions used for refresh tokens.
    services.AddDbContext<QuoteDbContext, SqlServerQuoteDbContext>(options =>
        options.UseSqlServer(connectionString));
}
else
{
    throw new InvalidOperationException(
        $"{ProviderSetting} must be '{SqliteProvider}' or '{SqlServerProvider}'.");
}
```

`QuotesApi/Data/SqlServerQuoteDbContext.cs`:

```csharp
using Microsoft.EntityFrameworkCore;

namespace QuotesApi.Data;

// The same model as QuoteDbContext, used when Database:Provider is SqlServer. It exists
// only so SQL Server has its own migrations and model snapshot: EF Core binds each
// migration to one context type, so the SQLite migrations (QuoteDbContext) and the SQL
// Server migrations (this type, in Migrations/SqlServer) are never mixed. The rest of
// the application keeps depending on QuoteDbContext.
//
// No IDesignTimeDbContextFactory: that interface is covariant, so the dotnet-ef tools
// would also use a factory for this type when asked for QuoteDbContext and put SQLite
// migrations in the SQL Server set. The tools build the real host instead; the provider
// is passed as arguments (README: "Adding a migration").
public sealed class SqlServerQuoteDbContext : QuoteDbContext
{
    public SqlServerQuoteDbContext(DbContextOptions<SqlServerQuoteDbContext> options)
        : base(options)
    {
    }
}
```

The repositories still ask for `QuoteDbContext`. `AddDbContext<QuoteDbContext, SqlServerQuoteDbContext>` hands them the SQL Server context, so no application code changed. `QuoteDbContext` gained only a protected constructor that the derived context calls.

## 4. Provider-specific migration strategy

- **SQLite:** `QuoteDbContext` and the seven existing migrations, unchanged, including the data-loss rebuild in `SecureCollectionOwner`.
- **SQL Server:** `SqlServerQuoteDbContext` and one migration, `InitialSqlServer`, generated by `dotnet ef` from the current model. No SQL Server database has ever existed, so there is no history to replay. Replaying the SQLite rebuild would be meaningless there.
- **No `EnsureCreated`:** startup calls the same `Database.MigrateAsync` for both providers. On SQL Server it also creates the database.

The generated migration is what SQL Server needs:

- `int IDENTITY(1,1)` keys;
- `nvarchar(450)` for the uniquely indexed `Users.Email` and `RefreshTokens.Token` (SQL Server cannot index `nvarchar(max)`);
- `nvarchar(80)` for `Collections.Name`;
- `datetimeoffset` (precision 7) for times;
- `uniqueidentifier` for `Version` and `FamilyId`;
- `bit` for `IsDeleted`;
- the same two cascade deletes as SQLite (no multiple-cascade-path problem).

How migrations stay separate: EF Core binds each migration to one context type through its `[DbContext(typeof(...))]` attribute. I checked the separation in three ways:

1. With the tools: `dotnet ef migrations list` showed the seven SQLite migrations for `--context QuoteDbContext` and only `InitialSqlServer` for `--context SqlServerQuoteDbContext`. `has-pending-model-changes` said "No changes have been made to the model since the last migration" for both.
2. In tests that run without Docker (`DatabaseProviderRegistrationTests`): each provider gets the right context type, provider and migration set, and `HasPendingModelChanges()` is false.
3. In CI against the real server: `Startup_SqlServerProvider_AppliesEverySqlServerMigrationWithNoPendingModelChanges`.

**A problem I found and removed.** I first added an `IDesignTimeDbContextFactory<SqlServerQuoteDbContext>`. `dotnet ef dbcontext info --context QuotesApi.Data.QuoteDbContext` then reported `Type: QuotesApi.Data.SqlServerQuoteDbContext, Provider: SqlServer`. The interface is covariant (`out TContext`), so the tools used it for the base type too. The next SQLite `migrations add` would have produced a SQL Server migration. There is no factory now. The tools build the real host, and the SQL Server command passes the provider as arguments (no credentials, nothing committed):

```powershell
dotnet ef migrations add <Name> --context QuoteDbContext
dotnet ef migrations add <Name> --context SqlServerQuoteDbContext --output-dir Migrations/SqlServer --namespace QuotesApi.Migrations.SqlServer `
  -- --Database:Provider=SqlServer --ConnectionStrings:DefaultConnection=Server=design-time-only
```

**Proof that the drift guard works.** I added `collection.HasIndex(c => c.Name)` to the model without a migration, as a temporary mutation that was reverted afterwards. All four `DatabaseProviderRegistrationTests` model checks failed: two SQLite, two SQL Server. Changing only `HasMaxLength(80)` to `81` failed the SQL Server checks but not SQLite, and that is correct: SQLite stores both as `TEXT`, so it needs no migration.

## 5. The Testcontainers fixture

`QuotesApi/Quotes.Tests.SqlServer/SqlServerContainerFixture.cs` (whole file):

```csharp
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Quotes.Tests.SqlServer;
using Testcontainers.MsSql;
using Xunit;

// One SQL Server container for the whole test assembly, started before the first test
// and removed after the last one.
[assembly: AssemblyFixture(typeof(SqlServerContainerFixture))]

namespace Quotes.Tests.SqlServer;

// Starts a real SQL Server 2022 container and hands out one new database per test
// factory. The container is owned by this fixture: every database it creates or drops
// lives on this container, never on a server named by external configuration.
public sealed partial class SqlServerContainerFixture : IAsyncLifetime
{
    // Tag for readability, digest for reproducibility: Docker pulls the digest, so the
    // image cannot change underneath the tests even if the tag is moved. Verified on
    // 2026-12-09 against mcr.microsoft.com (tags list and manifest Docker-Content-Digest).
    public const string Image =
        "mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04" +
        "@sha256:11927f5edc5122658e90b3a80ee36e8aef779310bf771415c1d89271859c73fd";

    // Includes the image pull on a fresh CI runner (no image cache between runs).
    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(8);
    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromMinutes(2);
    private const int CommandTimeoutSeconds = 60;

    private readonly MsSqlContainer _container;
    private int _disposed;

    public SqlServerContainerFixture()
    {
        // A new random password per run, held only in memory. It satisfies SQL Server's
        // complexity rules (upper case, lower case, digits and a symbol) and contains no
        // character that needs escaping in a connection string. Testcontainers maps the
        // container's port 1433 to a random free host port.
        var password = $"{Convert.ToHexString(RandomNumberGenerator.GetBytes(24))}a!";
        _container = new MsSqlBuilder(Image).WithPassword(password).Build();
    }

    public async ValueTask InitializeAsync()
    {
        using var timeout = new CancellationTokenSource(StartupTimeout);
        try
        {
            // The module's wait strategy runs a query through sqlcmd inside the
            // container; the check below confirms the server is reachable from here.
            await _container.StartAsync(timeout.Token);
            await VerifySqlServer2022Async(timeout.Token);
        }
        catch
        {
            // A half-started container must not outlive a failed initialization.
            await DisposeAsync();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
            return;

        // Testcontainers' resource reaper (Ryuk) also removes the container if the test
        // process dies before getting here.
        await _container.DisposeAsync().AsTask().WaitAsync(DisposeTimeout);
    }

    // A connection string for a database that does not exist yet; the API's startup
    // migration creates it. Never written to logs or test output (it holds the password).
    public string ConnectionStringFor(string databaseName)
    {
        EnsureTestDatabaseName(databaseName);
        return new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = databaseName
        }.ConnectionString;
    }

    public async Task<bool> DatabaseExistsAsync(string databaseName, CancellationToken ct)
    {
        await using var connection = await OpenMasterAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sys.databases WHERE name = @name";
        command.Parameters.AddWithValue("@name", databaseName);
        return (int)(await command.ExecuteScalarAsync(ct))! == 1;
    }

    // Drops one generated test database. Safe to call when startup or the migration
    // failed and the database was never created.
    public async Task DropDatabaseAsync(string databaseName, CancellationToken ct)
    {
        // The name is validated, so it can be bracket-quoted: DROP DATABASE cannot take
        // a parameter.
        EnsureTestDatabaseName(databaseName);

        // Only this database's pool; other tests' pools stay untouched.
        using (var pooled = new SqlConnection(ConnectionStringFor(databaseName)))
            SqlConnection.ClearPool(pooled);

        await using var connection = await OpenMasterAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            IF DB_ID(@name) IS NOT NULL
            BEGIN
                ALTER DATABASE [{databaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{databaseName}];
            END
            """;
        command.Parameters.AddWithValue("@name", databaseName);
        await command.ExecuteNonQueryAsync(ct);
    }

    public static string NewDatabaseName() => $"quotes_{Guid.NewGuid():N}";

    private static void EnsureTestDatabaseName(string databaseName)
    {
        if (!TestDatabaseName().IsMatch(databaseName))
            throw new ArgumentException("Only databases created by NewDatabaseName() can be used.", nameof(databaseName));
    }

    private async Task VerifySqlServer2022Async(CancellationToken ct)
    {
        await using var connection = await OpenMasterAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int)";
        var majorVersion = (int)(await command.ExecuteScalarAsync(ct))!;
        if (majorVersion != 16) // SQL Server 2022 is version 16
            throw new InvalidOperationException($"Expected SQL Server 2022 (16), but the container runs version {majorVersion}.");
    }

    private async Task<SqlConnection> OpenMasterAsync(CancellationToken ct)
    {
        var connection = new SqlConnection(new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = "master",
            CommandTimeout = CommandTimeoutSeconds
        }.ConnectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    [GeneratedRegex("^quotes_[0-9a-f]{32}$")]
    private static partial Regex TestDatabaseName();
}
```

**Image.** The tag was confirmed in MCR's tag list (`https://mcr.microsoft.com/v2/mssql/server/tags/list`). The digest is the `Docker-Content-Digest` header MCR returned for that tag's manifest on 2026-12-09. The plain `2022-CU28` tag was reportedly withdrawn by Microsoft, which is why CU27-GDR2 is used. Testcontainers parses the combined `tag@digest` reference correctly; I checked this locally with a scratch program, without Docker. The image is x64-only, which matches `ubuntu-latest`.

**Lifecycle:**

1. **Start.** An xUnit v3 `[assembly: AssemblyFixture]` creates one container per test run, before the first test.
2. **Password.** Each run generates its own random password, held only in memory. It is never written to a file, a log or the repository.
3. **Port.** Testcontainers maps port 1433 to a random free host port.
4. **Readiness.** The MsSql module waits until `sqlcmd` succeeds inside the container. The fixture then also checks from the test process that the server answers and is version 16 (SQL Server 2022).
5. **Startup timeout.** Start-up is bounded to 8 minutes, which includes the image pull, because there is no Docker cache on CI.
6. **Partial failure.** If start-up or the check fails, the fixture disposes the half-started container before rethrowing. Disposal is idempotent.
7. **Removal.** The container is removed after the last test, bounded to 2 minutes. If the process dies first, Testcontainers' resource reaper (Ryuk, left enabled) removes it.

**Local run without Docker.** Running the project here fails every test with `DotNet.Testcontainers.Builders.DockerUnavailableException: Docker is either not running or misconfigured`: 16 failed, 0 passed, **0 skipped**, exit code 1. That is the behaviour CI relies on: no Docker means a red build, not a silently green one.

## 6. The WebApplicationFactory override

`QuotesApi/Quotes.Tests.SqlServer/SqlServerApiFactory.cs`:

```csharp
protected override void ConfigureWebHost(IWebHostBuilder builder)
{
    // Not Development: the development user seed must never run in tests.
    builder.UseEnvironment("Testing");

    // Host settings, visible to AddInfrastructure when Program registers services.
    builder.UseSetting(InfrastructureExtensions.ProviderSetting, InfrastructureExtensions.SqlServerProvider);
    builder.UseSetting("ConnectionStrings:DefaultConnection", _sqlServer.ConnectionStringFor(DatabaseName));

    builder.ConfigureAppConfiguration((_, config) =>
    {
        RemoveMachineSpecificSources(config);
        config.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Jwt:Issuer"] = Issuer,
            ["Jwt:Audience"] = Audience,
            ["Jwt:AccessTokenMinutes"] = "15",
            ["Jwt:SigningKey"] = _signingKey,
            // Entra authentication does not touch the database; SQLite tests cover it.
            ["EntraId:Enabled"] = "false"
        });
    });

    builder.ConfigureTestServices(services =>
    {
        services.RemoveAll<IClock>();
        services.AddSingleton<IClock>(Clock);

        // Adds interceptors to the production options instead of replacing them:
        // UseSqlServer and the SQL Server migrations stay as configured by the API.
        services.ConfigureDbContext<SqlServerQuoteDbContext>(options =>
            options.AddInterceptors(SaveGate, CommitFailure));
    });
}
```

```csharp
public override async ValueTask DisposeAsync()
{
    try
    {
        // Host first: it owns the DbContexts and their pooled connections.
        await base.DisposeAsync();
    }
    finally
    {
        // Also runs when startup or the migration failed. Bounded, and not tied to
        // the test's token, so a cancelled test still cleans up.
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
        await _sqlServer.DropDatabaseAsync(DatabaseName, timeout.Token);
    }
}
```

**Why `UseSetting` and not `ConfigureAppConfiguration`.** `AddInfrastructure` reads `Database:Provider` while `Program` registers services. Values that a `WebApplicationFactory` adds through `ConfigureAppConfiguration` reach the configuration only when the host is built, which is too late for that read. My first version of `Startup_UnknownProviderInHostSettings_FailsBeforeServingRequests` used `ConfigureAppConfiguration`, and the API started normally with SQLite: the test failed and showed the problem. With `UseSetting` the setting is visible at registration time. A temporary probe (deleted afterwards) confirmed that the `UseSetting` connection string also overrides `appsettings.json`'s `Data Source=quotes.db`. Startup failed with "The wait operation timed out" after the probe's own 2-second connect timeout, not with "No such host is known" for `quotes.db`.

**What stays real:**

- the production SQL Server registration;
- middleware;
- JwtBearer authentication and authorization policies;
- ownership checks;
- the startup migration.

**What tests control:**

- `IClock`: a `FakeClock` with a sub-millisecond start time;
- the JWT signing key: random per factory;
- configuration isolation: User Secrets and unprefixed environment variables are removed;
- two EF Core interceptors added with `ConfigureDbContext<SqlServerQuoteDbContext>`, which appends to the production options instead of replacing them. A temporary probe (deleted) confirmed that the interceptor appears in the resolved context's options and that the provider is still SQL Server.

Entra ID is off in these tests; its handling does not touch the database and is covered by the SQLite tests.

`FakeClock.cs` and `ConcurrentSaveGate.cs` are compiled into both test projects as linked files, not copied. The save gate moved out of `QuotesApiFactory` into its own file unchanged; the SQLite integration tests passed three repeated runs afterwards.

## 7. Database isolation and cleanup

- **One database per factory.** Every test creates its own factory, and every factory gets a new database `quotes_<32 hex digits>` on the shared container. The startup migration creates it.
- **Seeding.** Each test creates its own users through `IUserRepository` (BCrypt work factor 4) and its quotes and collections through the API. There is no shared seed data and no shared factory. Test classes still run in parallel; separate databases cannot interfere.
- **Cleanup order:**
  1. the host is disposed first (it owns the `DbContext`s);
  2. the SqlClient pool of **that one** connection string is cleared;
  3. `ALTER DATABASE … SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE …` runs.
- **When cleanup runs.** It is in a `finally` block, so it also runs after a failed test or a failed startup. `IF DB_ID(@name) IS NOT NULL` makes it safe when the database was never created. The drop has a 1-minute timeout of its own, not the test's token, so a cancelled test still cleans up.
- **Safety:**
  - Only names that match `^quotes_[0-9a-f]{32}$` are accepted. That regex is what makes bracket-quoting the name in `DROP DATABASE` safe, because `DROP DATABASE` cannot take a parameter.
  - The connection always comes from the fixture's own container, never from external configuration, so no other database can be dropped.
- **Tests that prove it:**
  - `Database_TwoFactories_UseSeparateCatalogsAndDoNotShareData`;
  - `Database_AfterTheFactoryIsDisposed_IsDropped`;
  - `Database_StartupFailsBeforeTheMigration_DisposeStillSucceedsAndLeavesNoDatabase`.

## 8. SQL Server error handling and concurrency

**Duplicate collection item (audit finding H1).** Two requests add the same quote to a collection at the same moment. On SQL Server, the losing `INSERT` can fail on the `CollectionItems` primary key (error 2627) before EF Core checks the collection's `Version`. Before this change only SQLite's code (1555) was translated, so SQL Server would have answered 500.

```csharp
catch (DbUpdateException ex) when (
    IsPrimaryKeyViolation(ex.InnerException)
    && ex.Entries.Any(failedEntry => failedEntry.Entity is CollectionItem && failedEntry.State == EntityState.Added))
{
    // The database can check the item key before EF Core checks the root version:
    // another request added the same quote first. Any other database error,
    // including other constraint violations and deadlocks, is not caught here.
    throw new DbUpdateConcurrencyException("Another request added the same quote to the collection.", ex);
}
```

```csharp
private static bool IsPrimaryKeyViolation(Exception? exception) => exception switch
{
    SqliteException sqlite => sqlite.SqliteExtendedErrorCode == SqlitePrimaryKeyConstraint,
    SqlException sqlServer => sqlServer.Number == SqlServerPrimaryKeyViolation,
    _ => false
};

public async Task<bool> DeleteAsync(int id, CancellationToken ct)
{
    var collection = await GetByIdAsync(id, ct);
    if (collection is null)
        return false;

    _context.Collections.Remove(collection);
    await _context.SaveChangesAsync(ct);
    _logger.LogInformation("Deleted collection {CollectionId}", id);
    return true;
}
```

The translation is narrow: only 2627 (`PRIMARY KEY` or `UNIQUE` constraint), and only when an *added* `CollectionItem` is among the failed entries. Unique-*index* violations (2601), foreign-key errors, deadlocks (1205), timeouts and every other database error still reach `ExceptionMiddleware` as 500.

**Refresh-token rotation (audit finding H2).** On SQLite the transaction takes the write lock before the token is read. SQL Server uses READ COMMITTED, so two requests can both read the token. The existing `RevokedAt` concurrency token then decides, and the code needed no change, only accurate comments:

```csharp
// The provider's default isolation level; what that means differs:
// - SQLite: Microsoft.Data.Sqlite starts the transaction with BEGIN IMMEDIATE
//   (unless the level is ReadUncommitted), which takes the database's write lock
//   now, before the token is read; a second writer waits (busy timeout) until this
//   transaction commits or rolls back. RefreshTokenApiTests checks this.
// - SQL Server: READ COMMITTED, which takes no lock up front, so two requests can
//   read the same token. The RevokedAt concurrency token (QuoteDbContext) then
//   decides: the second UPDATE waits for the first to commit, matches no row, and
//   throws DbUpdateConcurrencyException; RefreshTokenService rolls back and retries,
//   which runs reuse detection. Quotes.Tests.SqlServer checks this.
public Task<IDbContextTransaction> BeginWriteTransactionAsync(CancellationToken ct) =>
    _context.Database.BeginTransactionAsync(ct);
```

**Not done, on purpose:**

- no `EnableRetryOnFailure`, which rejects user-initiated transactions;
- no higher isolation level, because SERIALIZABLE would turn the two reads into a likely deadlock;
- no catch for deadlocks.

If CI shows a deadlock or a security invariant breaking, the test fails and I will report the evidence before changing anything.

**Deterministic concurrency.** `ConcurrentSaveGate` holds the first two `SaveChanges` calls until both have arrived, then releases both. The two requests therefore meet inside SQL Server every time, instead of racing by luck. `CommitFailureInjector` throws at `COMMIT`, after the `UPDATE` and `INSERT` have already run on the server, so the rollback test checks a real rollback.

## 9. SQL Server test coverage

| # | Class | Test | Why it needs SQL Server |
| --- | --- | --- | --- |
| 1 | `SqlServerInfrastructureTests` | `Startup_SqlServerProvider_ResolvesSqlServerContextConnectedToSqlServer2022` | Proves the provider, the context type, server version 16 and the per-test catalog |
| 2 | `SqlServerInfrastructureTests` | `Startup_SqlServerProvider_AppliesEverySqlServerMigrationWithNoPendingModelChanges` | The SQL Server migration set is applied in full, no pending migrations or model changes, exact table list |
| 3 | `SqlServerInfrastructureTests` | `Database_TwoFactories_UseSeparateCatalogsAndDoNotShareData` | Catalog isolation: data in one factory never appears in another |
| 4 | `SqlServerInfrastructureTests` | `Database_AfterTheFactoryIsDisposed_IsDropped` | Cleanup: the catalog is dropped after dispose |
| 5 | `SqlServerInfrastructureTests` | `Database_StartupFailsBeforeTheMigration_DisposeStillSucceedsAndLeavesNoDatabase` | Cleanup after a failed startup (unknown provider), no database left |
| 6 | `SqlServerQuoteApiTests` | `CreateQuote_ThenGetById_RoundTripsUnicodeTextThroughSqlServer` | `nvarchar` round trip of non-Latin text, owner key stored |
| 7 | `SqlServerQuoteApiTests` | `CreateQuote_InvalidBody_Returns400ValidationProblemDetailsAndSavesNothing` | ValidationProblemDetails, nothing written to SQL Server |
| 8 | `SqlServerQuoteApiTests` | `CreateQuote_WithoutAccessToken_Returns401AndSavesNothing` | 401 without a token, nothing written |
| 9 | `SqlServerQuoteApiTests` | `DeleteQuote_OwnedByAnotherUser_Returns403AndTheQuoteIsNotDeleted` | Ownership: 403 and the row is not soft-deleted |
| 10 | `SqlServerCollectionConcurrencyTests` | `AddItem_SameQuoteConcurrently_OneSucceedsOneConflictsAndOneItemIsSaved` | **H1**: duplicate-key race returns 409 (not 500); exactly one item saved |
| 11 | `SqlServerCollectionConcurrencyTests` | `AddItem_TwoQuotesConcurrentlyIntoTheLastFreeSlot_OnlyOneIsSavedAndTheLimitHolds` | The 50-item limit under SQL Server row locks and the `Version` token |
| 12 | `SqlServerRefreshTokenTests` | `Login_WithDifferentlyCasedAndPaddedEmail_FindsTheNormalizedUser` | Normalized email contract under a case-insensitive collation |
| 13 | `SqlServerRefreshTokenTests` | `Refresh_ThenReuseOfTheReplacedToken_Returns401AndRevokesTheWholeFamily` | Reuse detection revokes the whole family (persisted state) |
| 14 | `SqlServerRefreshTokenTests` | `Refresh_SameTokenConcurrently_OneSucceedsOneDetectsReuseAndNoActiveTokenRemains` | **H2**: concurrent refresh under READ COMMITTED: one 200, one 401, two tokens, none active |
| 15 | `SqlServerRefreshTokenTests` | `Logout_AtASubMillisecondTime_StoresRevokedAtAndExpiresAtWithFullPrecision` | `datetimeoffset(7)` keeps sub-millisecond `RevokedAt`/`ExpiresAt` exactly (a concurrency token) |
| 16 | `SqlServerRefreshTokenTests` | `Refresh_WhenCommitFails_RollsBackAndLeavesTheOriginalTokenActiveWithNoReplacement` | A failure at `COMMIT` rolls back the `UPDATE` and `INSERT`; the original token still works |

Persisted state, not only status codes, is checked in every security and concurrency test: the collection items saved, every token in the family, `RevokedAt`, `ReplacedByToken`, and soft deletion.

Example (concurrent refresh), from `SqlServerRefreshTokenTests.cs`:

```csharp
[Fact]
public async Task Refresh_SameTokenConcurrently_OneSucceedsOneDetectsReuseAndNoActiveTokenRemains()
{
    // Arrange
    var (client, login) = await LoginAsync();
    using var _ = client;
    _factory.SaveGate.Arm();

    // Act: both requests read the token, then write at the same moment
    var responses = await Task.WhenAll(RefreshAsync(client, login.RefreshToken), RefreshAsync(client, login.RefreshToken));

    // Assert: the loser's UPDATE matches no row (RevokedAt concurrency token), it
    // retries, sees the replaced token and revokes the family. No 500, no deadlock.
    responses.Select(response => response.StatusCode).Should()
        .BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Unauthorized]);
    var family = await LoadFamilyAsync(login.RefreshToken);
    family.Should().HaveCount(2, "the original and exactly one replacement");
    family.Count(token => token.IsActive(_factory.Clock.UtcNow)).Should().Be(0);
    foreach (var response in responses)
        response.Dispose();
}
```

Not duplicated from the 278 SQLite tests: Entra ID, configuration isolation, cancellation, every validation case, and the SQLite migration upgrades. None of these depends on the database engine.

**About the collation test.** SQL Server's default collation (`SQL_Latin1_General_CP1_CI_AS`) compares text case-insensitively; SQLite compares it exactly. The application does not rely on either: `User.NormalizeEmail` trims and lower-cases the address on save and on login. The test checks that contract on SQL Server, including that the stored value is the normalized one. It does not invent a new case-sensitivity rule.

## 10. GitHub Actions

The new job in `.github/workflows/ci.yml`:

```yaml
#   sqlserver-integration: runs Quotes.Tests.SqlServer against a real SQL Server 2022
#                          container started by Testcontainers (needs Docker).
#
# No secrets are used. Entra ID stays disabled by configuration; the tests enable it
# with a fake tenant, sign tokens with an in-memory RSA key and never contact Azure.
# Each test creates its own database (SQLite in memory, or a new SQL Server catalog)
# and a random signing key. The SQL Server password is generated per run, in memory.
name: CI

on:
  push:
    branches:
      - main
      - day3
      - "day3-*"
  pull_request:
    branches:
      - main

# Read-only access to the repository contents is all the job needs.
permissions:
  contents: read

# The test projects each job runs (checked against QuotesApi.slnx in build-and-test).
env:
  FAST_TEST_PROJECTS: >-
    QuotesApi/Quotes.Tests.Unit/Quotes.Tests.Unit.csproj
    QuotesApi/Tests.Domain/Tests.Domain.csproj
    QuotesApi/Quotes.Tests.Integration/Quotes.Tests.Integration.csproj
  SQLSERVER_TEST_PROJECT: QuotesApi/Quotes.Tests.SqlServer/Quotes.Tests.SqlServer.csproj

# A newer push to the same branch or PR replaces the run that is still in progress.
concurrency:
  group: ci-${{ github.workflow }}-${{ github.ref }}
  cancel-in-progress: true

jobs:
  build-and-test:
    name: Build and test (.NET 10, Release)
    runs-on: ubuntu-latest
    timeout-minutes: 20

    env:
      DOTNET_NOLOGO: "true"
      DOTNET_CLI_TELEMETRY_OPTOUT: "true"
      DOTNET_SKIP_FIRST_TIME_EXPERIENCE: "true"

    steps:
      - name: Check out
        uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1 # v7.0.1
        with:
          persist-credentials: false

      - name: Set up .NET 10
        uses: actions/setup-dotnet@0f4a354dd5547a28c70b7853dbd95d5b67886e73 # v6.1.0
        with:
          dotnet-version: "10.0.x"

      - name: Restore
        run: dotnet restore QuotesApi.slnx

      - name: Build (Release)
        run: dotnet build QuotesApi.slnx --configuration Release --no-restore

      # Every test project in the solution must be run by one of the two jobs, so a new
      # project cannot be left out of the explicit lists silently.
      - name: Check every test project is run
        run: |
          expected="$(printf '%s\n' $FAST_TEST_PROJECTS $SQLSERVER_TEST_PROJECT | sort)"
          actual="$(grep -o 'Path="[^"]*\.csproj"' QuotesApi.slnx | sed 's/^Path="//; s/"$//' \
            | grep -v '^QuotesApi/QuotesApi.csproj$' | sort)"
          if [ "$expected" != "$actual" ]; then
            echo "::error::Test projects in QuotesApi.slnx differ from the projects CI runs."
            diff <(echo "$expected") <(echo "$actual") || true
            exit 1
          fi

      # The three Docker-free projects, explicitly (Quotes.Tests.SqlServer runs in its own
      # job). Each runs even if an earlier one failed; any failure fails the step.
      # --blame-hang-timeout stops a hung test after 5 minutes and names it in the log.
      # --blame-hang-dump-type none: no memory dump is written, because a dump of the
      # test process can contain in-memory keys and tokens and is not needed to identify
      # the test.
      - name: Test (unit, domain, SQLite integration)
        run: |
          status=0
          for project in $FAST_TEST_PROJECTS; do
            name="$(basename "$project" .csproj)"
            dotnet test "$project" \
              --configuration Release \
              --no-build \
              --logger "trx;LogFileName=$name.trx" \
              --results-directory TestResults \
              --blame-hang-timeout 5m \
              --blame-hang-dump-type none || status=1
          done
          exit $status

      # Runs even when the tests fail, so the TRX reports are available for diagnosis.
      # Only *.trx files are uploaded, never other diagnostics from TestResults.
      - name: Upload test results
        if: ${{ always() }}
        uses: actions/upload-artifact@cf430e030ddbb5b0abf93d22962f4752f3646cd9 # v7.0.2
        with:
          name: test-results
          path: TestResults/**/*.trx
          if-no-files-found: warn
          retention-days: 14
```

The existing `build-and-test` job still builds the **whole** solution (including `Quotes.Tests.SqlServer`) but runs only the three Docker-free projects, explicitly:

```yaml
      - name: Test (unit, domain, SQLite integration)
        run: |
          status=0
          for project in $FAST_TEST_PROJECTS; do
            name="$(basename "$project" .csproj)"
            dotnet test "$project" \
              --configuration Release \
              --no-build \
              --logger "trx;LogFileName=$name.trx" \
              --results-directory TestResults \
              --blame-hang-timeout 5m \
              --blame-hang-dump-type none || status=1
          done
          exit $status
```

**Safeguards:**

| Requirement | How |
| --- | --- |
| Docker missing → fail | `docker version` / `docker info` step; and the fixture throws, which fails every test |
| Skipped test → fail | `xunit.runner.json`: `"failSkips": true`. Verified locally in a scratch project: with `false`, `Passed! … Skipped: 1`, exit 0; with `true`, the skipped test is reported as `Failed`, exit 1 |
| Zero tests → fail | `.github/scripts/check_trx.py` requires `total > 0` and `executed == passed == total`. Locally it passed on the three fast reports and failed on a report that had one failed test |
| New test project not run | "Check every test project is run" compares `QuotesApi.slnx` with the two project lists |
| Bounded time | Job timeouts of 20 and 25 minutes, `--blame-hang-timeout 5m`, an 8-minute container start-up limit |
| No sensitive dumps | `--blame-hang-dump-type none`; only `*.trx` files are uploaded (separate artifact `sqlserver-test-results`) |
| No credentials | No secrets used; the SA password is random per run and only in memory |
| Least privilege, pinned actions | Unchanged: `contents: read`; the same commit-SHA pins for `checkout`, `setup-dotnet` and `upload-artifact` |

The two jobs run in parallel. Each is an independent signal, and the total wall time is lower.

## 11. Local verification (Windows, no Docker)

Commands (from the repository root; the same as CI's `build-and-test`):

```powershell
dotnet restore .\QuotesApi.slnx
dotnet build .\QuotesApi.slnx -c Release --no-restore
dotnet test .\QuotesApi\Quotes.Tests.Unit\Quotes.Tests.Unit.csproj -c Release --no-build
dotnet test .\QuotesApi\Tests.Domain\Tests.Domain.csproj -c Release --no-build
dotnet test .\QuotesApi\Quotes.Tests.Integration\Quotes.Tests.Integration.csproj -c Release --no-build
```

Results on 2026-12-09:

| Check | Result |
| --- | --- |
| Restore | succeeded |
| Release build, whole solution, `--no-incremental` | **0 warnings, 0 errors**, 5 projects including `Quotes.Tests.SqlServer` (4.76 s) |
| `Quotes.Tests.Unit` | 177 passed, 0 failed, 0 skipped |
| `Tests.Domain` | 26 passed, 0 failed, 0 skipped |
| `Quotes.Tests.Integration` | 289 passed, 0 failed, 0 skipped (14 s test run) |
| Total Docker-free | **492 passed** (481 before + 11 new provider-registration tests); the three test steps took 30.19 s |
| Three repeated integration runs | 289/289 each; 21.96 s, 20.26 s, 20.18 s wall |
| `check_trx.py` on the three reports | passed |
| `Quotes.Tests.SqlServer` without Docker | 16 failed (`DockerUnavailableException`), 0 skipped, exit 1, as intended |
| SQL Server runtime | **PENDING CI** |

The local commands never start the SQL Server fixture: they do not run that project, and this machine has no Docker to start it with.

## 12. CI verification

**PENDING.** The branch has not been pushed yet. The results of the first real `sqlserver-integration` run will be recorded here:

- test counts;
- duration, including the image pull;
- the run's URL.

Until then, SQL Server compatibility is **compiled and designed, not verified**.

## 13. What did I learn?

- SQLite migrations are provider-specific code; one EF Core model can need a second migration set.
- EF Core binds migrations to a context **type**, so a derived context is the smallest way to keep two sets apart.
- `IDesignTimeDbContextFactory<out T>` is covariant. A factory for a derived context can quietly hijack the base context in the tools.
- In minimal hosting, `WebApplicationFactory.ConfigureAppConfiguration` is too late for settings read while services are registered; `UseSetting` is not.
- On SQL Server, READ COMMITTED does not lock on read. Correctness under concurrency came from the optimistic concurrency token, not from the transaction.
- SQL Server reports a duplicate primary key as error 2627, SQLite as 1555. Error translation that names one provider is provider-coupled code.
- `dotnet test` passes when zero tests run, so CI has to check that tests actually ran.

## 14. What would break this?

- Changing the model without a migration for **both** providers. `DatabaseProviderRegistrationTests` fails locally, and the SQL Server migration test fails in CI.
- Adding an `IDesignTimeDbContextFactory` for `SqlServerQuoteDbContext`: SQLite migrations would land in the SQL Server set.
- Turning on `EnableRetryOnFailure`: refresh-token rotation would throw `InvalidOperationException`.
- Removing `RevokedAt` as a concurrency token. On SQL Server, two concurrent refreshes could then both succeed, and the concurrent-refresh test would fail.
- Microsoft withdrawing the pinned image digest from MCR. The container would not start, so the job fails loudly, not silently.
- Running `dotnet test .\QuotesApi.slnx` on a machine without Docker. Every SQL Server test fails, by design.
- Setting `Database:Provider=SqlServer` without a matching connection string: startup stops with a clear message.

## 15. Known limitations

- **SQL Server runtime results are pending CI.** Locally the SQL Server project is only compiled, plus the probes and the Docker-free registration tests described above.
- The SQL Server job pulls about 1.5 GB per run (no image cache on GitHub-hosted runners).
- Running production on SQL Server (server, credentials, backups, `Encrypt` settings) is out of scope. The API can be configured for it, but no deployment configuration is committed.
- The Testcontainers connection string sets `TrustServerCertificate=True`. That is acceptable only for the throwaway local container; production connection strings come from configuration.
- The SQL Server migration history starts at `InitialSqlServer`. An existing SQLite database cannot be "upgraded" to SQL Server; moving data would be a separate migration task.
- With SQL Server's case-insensitive collation, the unique `Users.Email` index treats case variants as equal. That matches `NormalizeEmail`, but non-ASCII case rules can differ between `ToLowerInvariant` and the collation (not exercised: there is no sign-up endpoint).
- Entra ID tests run on SQLite only (no database-specific behaviour).
- `dotnet ef` reports tools version 10.0.15 against runtime 10.0.16 (a warning only; generation and listing worked).
