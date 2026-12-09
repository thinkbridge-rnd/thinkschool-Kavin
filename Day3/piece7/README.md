# Piece 7 - Real SQL Server in CI with Testcontainers

## 1. Assessment objective

Run the API's integration tests against a **real SQL Server 2022**, not only SQLite:

- start the server in a container with Testcontainers, from an asynchronous fixture;
- point `WebApplicationFactory` at it and apply the real EF Core migrations on startup;
- give every test its own data and database, and remove the container afterwards;
- run these tests in GitHub Actions.

Docker is not installed on my Windows laptop (a deliberate decision for now). So the SQL Server tests are **compiled locally and executed only in CI**. This README keeps the two kinds of evidence apart: local results are in section 11, and CI results are in section 12. The first CI run (#13) found one real defect, fixed in section 17. CI run #16 then passed both jobs, including the real SQL Server 2022 tests.

## 2. Implementation summary

The existing migrations could not simply be pointed at SQL Server. They use SQLite types (`INTEGER`, `TEXT`, `Sqlite:Autoincrement`) and a hand-written table rebuild with `PRAGMA foreign_keys`. So the API now supports a second provider, and SQLite stays the default.

| Area | Change |
| --- | --- |
| Provider selection | `Database:Provider` = `Sqlite` (default when absent) or `SqlServer`; any other value stops startup. A SQL Server connection string must parse and must name a non-system database |
| SQL Server migrations | `SqlServerQuoteDbContext` (same model) with its own migration set and snapshot in `Migrations/SqlServer/`, generated from the current model |
| Duplicate collection item race | `CollectionRepository` now also maps SQL Server error 2627 to the existing 409 conflict, and nothing else |
| Refresh-token transaction | Behaviour unchanged; the comments now describe both providers correctly |
| Tests | New project `Quotes.Tests.SqlServer` (17 tests). Plus 27 Docker-free tests in `Quotes.Tests.Integration`: 24 provider-registration and connection-string cases and 3 SQLite provider-isolation cases |
| CI | The existing job runs the three Docker-free projects explicitly. A new `sqlserver-integration` job runs the SQL Server tests |

Package added: `Microsoft.EntityFrameworkCore.SqlServer` 10.0.16. All three EF Core packages (`Design`, `Sqlite`, `SqlServer`) are pinned together to 10.0.16, the version the earlier floating `10.0.*` resolved to and the newest 10.0.x on nuget.org on 2026-12-09. Test-only: `Testcontainers.MsSql` 4.17.0 (latest stable on nuget.org on 2026-12-09, MIT licence).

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
    ValidateSqlServerConnectionString(connectionString);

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

SQL Server connection strings are validated before they are used:

```csharp
// The startup migration creates the named database and its tables, so the name must be
// explicit and must not be a system database (migrating into master would put the
// API's tables there). The string is only parsed here; UseSqlServer gets it unchanged,
// so every other option is kept. Messages never repeat the string: it may hold a
// password.
private static void ValidateSqlServerConnectionString(string connectionString)
{
    string database;
    try
    {
        database = new SqlConnectionStringBuilder(connectionString).InitialCatalog.Trim();
    }
    catch (Exception ex) when (ex is ArgumentException or FormatException or KeyNotFoundException)
    {
        // The parser's message can quote part of the string, so it is not passed on.
        throw new InvalidOperationException(
            "ConnectionStrings:DefaultConnection is not a valid SQL Server connection string.");
    }

    if (database.Length == 0)
        throw new InvalidOperationException(
            "ConnectionStrings:DefaultConnection must name the database (Database or Initial Catalog).");

    if (SqlServerSystemDatabases.Contains(database, StringComparer.OrdinalIgnoreCase))
        throw new InvalidOperationException(
            $"ConnectionStrings:DefaultConnection must not use the SQL Server system database '{database}'.");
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

**A problem I found and removed.** I first added an `IDesignTimeDbContextFactory<SqlServerQuoteDbContext>`. `dotnet ef dbcontext info --context QuotesApi.Data.QuoteDbContext` then reported `Type: QuotesApi.Data.SqlServerQuoteDbContext, Provider: SqlServer`. The interface is covariant (`out TContext`), so the tools used it for the base type too. The next SQLite `migrations add` would have produced a SQL Server migration. There is no factory now. The tools build the real host, and **both** commands name their provider as application arguments (no credentials, nothing committed):

```powershell
dotnet ef migrations add <Name> --context QuoteDbContext -- --Database:Provider=Sqlite
dotnet ef migrations add <Name> --context SqlServerQuoteDbContext --output-dir Migrations/SqlServer --namespace QuotesApi.Migrations.SqlServer `
  -- --Database:Provider=SqlServer "--ConnectionStrings:DefaultConnection=Server=design-time-only;Database=QuotesApiDesignTime"
```

I checked both with `Database__Provider=SqlServer` set in the environment of the tool commands:

- The SQLite command reported `Type: QuotesApi.Data.QuoteDbContext`, `Provider name: Microsoft.EntityFrameworkCore.Sqlite`, listed the 7 SQLite migrations and had no pending model changes.
- The SQL Server command reported `SqlServerQuoteDbContext`, database `QuotesApiDesignTime`, the single `InitialSqlServer` migration and no pending model changes.
- **Why the SQLite argument is needed:** without it, the same environment made `--context QuoteDbContext` resolve the SQL Server context.
- The old placeholder without a database name is now rejected (`must name the database`).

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
    // One line on purpose: CI pulls the same reference first and checks it matches.
    public const string Image = "mcr.microsoft.com/mssql/server:2022-CU27-GDR2-ubuntu-22.04@sha256:11927f5edc5122658e90b3a80ee36e8aef779310bf771415c1d89271859c73fd";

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
        catch (Exception startupFailure)
        {
            // A half-started container must not outlive a failed initialization. If removing
            // it fails too, both errors are reported, each with its own stack trace; the
            // start-up failure stays first because it is the cause. Neither message holds
            // the password (it is only in the container's environment and connection string).
            try
            {
                await DisposeAsync();
            }
            catch (Exception cleanupFailure)
            {
                throw new AggregateException(
                    "SQL Server container start-up failed, and removing the half-started container failed too.",
                    startupFailure, cleanupFailure);
            }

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
5. **Startup timeout.** Start-up is bounded to 8 minutes. In CI the image is pulled beforehand in its own step (section 10), so the fixture normally only starts the container.
6. **Partial failure.** If start-up or the check fails, the fixture disposes the half-started container, then rethrows the original exception with its stack trace. If disposing fails too, it throws an `AggregateException` holding both errors, start-up failure first; neither message contains the password. Disposal is idempotent.
7. **Removal.** The container is removed after the last test, bounded to 2 minutes. If the process dies first, Testcontainers' resource reaper (Ryuk, left enabled) removes it.

**Without Docker.** Running the project's tests on this laptop (before the review corrections, when it had 16 tests) failed every test with `DotNet.Testcontainers.Builders.DockerUnavailableException: Docker is either not running or misconfigured`: 16 failed, 0 passed, **0 skipped**, exit code 1. `dotnet test --list-tests` discovers all 17 tests without starting anything (no Docker message in the output). That is the behaviour CI relies on: no Docker means a red build, not a silently green one.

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

**The same pin in the SQLite factory (review H1).** `QuotesApiFactory` originally relied on replacing the database registration after it was made. With `Database__Provider=SqlServer` and a sentinel connection string set in the environment, the unfixed factory **tried to open a SQL Server connection** to `sentinel-host.invalid`, a reserved name that never resolves, so nothing was reached. It now pins both values the same way:

```csharp
builder.UseEnvironment("Testing");

// Program reads Database:Provider and the connection string while it registers
// services, before ConfigureAppConfiguration below removes environment variables and
// User Secrets. UseSetting values are visible at that point and win over both, so a
// developer's Database__Provider=SqlServer can never redirect these tests.
// SqliteProviderIsolationTests checks this.
builder.UseSetting(InfrastructureExtensions.ProviderSetting, InfrastructureExtensions.SqliteProvider);
builder.UseSetting("ConnectionStrings:DefaultConnection", DatabaseConnectionString);
```

`SqliteProviderIsolationTests` runs in a collection with `DisableParallelization = true`, because it sets process environment variables, and it restores them in `finally`. It checks three things:

- **Default factory:** it resolves exactly `QuoteDbContext`, on SQLite.
- **Connection:** the connection string is the factory's own, and the host's own setting matches it. The open connection is the factory's in-memory database (no file) and starts empty.
- **Hostile environment:** with `Database__Provider=SqlServer` and a sentinel connection string set, the factory still uses its SQLite database in both `Testing` and `Development` (where User Secrets load).

**Mutation checks:**

- Removing the provider `UseSetting` made both environment cases fail.
- Removing the connection-string `UseSetting` made all three fail.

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

`FakeClock.cs` and `ConcurrentSaveGate.cs` are compiled into both test projects as linked files, not copied. The save gate moved out of `QuotesApiFactory` into its own file and was later generalized to groups (section 8); `Arm()` keeps the original two-request behaviour, and the SQLite concurrency tests still pass.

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

**Deterministic concurrency.** `ConcurrentSaveGate` queues groups of `SaveChanges` calls. Each group is held until all its members have arrived, then released together, so requests meet inside SQL Server every time, instead of racing by luck. `Arm()` is the original single group of two. Each wait is bounded (15 s).

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Quotes.Tests.Integration;

// Makes concurrent requests reach the database at the same moment. Arm(sizes) queues
// groups: the next `size` SaveChanges calls are held until all of them have arrived, then
// released together; the following calls form the next group. Arm() is one group of two.
// Each wait is bounded, so a group that never fills fails the request with a
// TimeoutException instead of hanging. Also compiled into Quotes.Tests.SqlServer (linked).
internal sealed class ConcurrentSaveGate : SaveChangesInterceptor
{
    private static readonly TimeSpan GroupTimeout = TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    private readonly Queue<Group> _groups = new();

    public void Arm() => Arm(2);

    public void Arm(params int[] groupSizes)
    {
        if (groupSizes.Length == 0 || groupSizes.Any(size => size < 2))
            throw new ArgumentException("Each group needs at least two participants.", nameof(groupSizes));

        lock (_lock)
        {
            foreach (var size in groupSizes)
                _groups.Enqueue(new Group(size));
        }
    }

    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Group? group;
        lock (_lock)
        {
            if (!_groups.TryPeek(out group))
                return result; // not armed, or every group has been released

            if (++group.Arrivals == group.Size)
            {
                _groups.Dequeue();
                group.Complete.SetResult();
            }
        }

        // Every participant of the group must reach SaveChanges before any can write.
        await group.Complete.Task.WaitAsync(GroupTimeout, cancellationToken);
        return result;
    }

    private sealed class Group(int size)
    {
        public int Size { get; } = size;
        public int Arrivals { get; set; }
        public TaskCompletionSource Complete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
```

I checked the grouping with a temporary test (deleted). `Arm(3, 2)` held two calls until a third arrived, then held one call until a fifth arrived, then let later calls through. An unfilled group threw `TimeoutException` after about 15 s.

**Three concurrent refreshes (review M1).** `RefreshTokenService` retries a concurrency conflict once. Under READ COMMITTED, three requests can need a second retry:

1. All three read the active token. One rotates it; two conflict and retry.
2. Both retries load the family while the new token is still active, and both revoke it.
3. The second revocation's `UPDATE` matches no row and throws a second `DbUpdateConcurrencyException`. Nothing catches it, so `ExceptionMiddleware` answers **409**.

The family does end fully revoked, so the security invariant holds, but the response breaks the single-401 contract for refresh failures. The new test forces exactly this case: `Arm(3, 2)`, where group 2 is the two retries' saves. It asserts the intended contract: one 200, two 401, no 500, two tokens, none active, and the original replaced by the committed replacement.

```csharp
[Fact]
public async Task Refresh_SameTokenThreeTimesConcurrently_OneSucceedsTheOthersAre401AndNoActiveTokenRemains()
{
    // Arrange: group 1 holds the three first saves, so all three requests write at the
    // same moment; one rotates, two conflict and retry. Group 2 holds those two retries'
    // saves, so both revoke the family at the same moment too: the worst case for the
    // single retry in RefreshTokenService. Bounded: a group that never fills times out.
    var (client, login) = await LoginAsync();
    using var _ = client;
    _factory.SaveGate.Arm(3, 2);

    // Act
    var responses = await Task.WhenAll(
        RefreshAsync(client, login.RefreshToken),
        RefreshAsync(client, login.RefreshToken),
        RefreshAsync(client, login.RefreshToken));

    // Assert: the database first, so a status mismatch still shows the security state
    var family = await LoadFamilyAsync(login.RefreshToken);
    var original = family.Single(token => token.Token == TokenService.HashRefreshToken(login.RefreshToken));
    family.Should().HaveCount(2, "the original and exactly one committed replacement");
    original.ReplacedByToken.Should().Be(family.Single(token => token != original).Token);
    family.Count(token => token.IsActive(_factory.Clock.UtcNow)).Should().Be(0, "reuse detection revoked the family");
    responses.Select(response => response.StatusCode).Should().NotContain(HttpStatusCode.InternalServerError);
    responses.Select(response => response.StatusCode).Should()
        .BeEquivalentTo([HttpStatusCode.OK, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized],
            "refresh failures share one answer (401), whatever the race");
    foreach (var response in responses)
        response.Dispose();
}
```

I predicted this test would fail with one 409. **CI run #13 confirmed it** (section 12). The correction is in section 17; the test's expected outcomes are unchanged. `CommitFailureInjector` throws at `COMMIT`, after the `UPDATE` and `INSERT` have already run on the server, so the rollback test checks a real rollback.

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
| 15 | `SqlServerRefreshTokenTests` | `Refresh_SameTokenThreeTimesConcurrently_OneSucceedsTheOthersAre401AndNoActiveTokenRemains` | **Review M1**: three concurrent refreshes, with the two retries also colliding: one 200, two 401, no 500, two tokens, none active |
| 16 | `SqlServerRefreshTokenTests` | `Logout_AtASubMillisecondTime_StoresRevokedAtAndExpiresAtWithFullPrecision` | `datetimeoffset(7)` keeps sub-millisecond `RevokedAt`/`ExpiresAt` exactly (a concurrency token) |
| 17 | `SqlServerRefreshTokenTests` | `Refresh_WhenCommitFails_RollsBackAndLeavesTheOriginalTokenActiveWithNoReplacement` | A failure at `COMMIT` rolls back the `UPDATE` and `INSERT`; the original token still works |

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

**About the collation test.** SQL Server's default collation (`SQL_Latin1_General_CP1_CI_AS`) compares text case-insensitively; SQLite compares it exactly. The application does not rely on either: `User.NormalizeEmail` trims and lower-cases the address on save and on login. The test verifies that existing contract on SQL Server with the default container collation, including that the stored value is the normalized one. It does not prove behaviour under every possible collation configuration, and it does not invent a new case-sensitivity rule.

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

      # dotnet test also succeeds when no test ran or a test was skipped; this does not.
      # A missing report fails too. No test counts are hard-coded.
      - name: Check test reports
        run: |
          reports=()
          for project in $FAST_TEST_PROJECTS; do
            reports+=("TestResults/$(basename "$project" .csproj).trx")
          done
          python3 .github/scripts/check_trx.py "${reports[@]}"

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

The existing `build-and-test` job still builds the **whole** solution (including `Quotes.Tests.SqlServer`) but runs only the three Docker-free projects, explicitly, and then checks their reports:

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

      - name: Check test reports
        run: |
          reports=()
          for project in $FAST_TEST_PROJECTS; do
            reports+=("TestResults/$(basename "$project" .csproj).trx")
          done
          python3 .github/scripts/check_trx.py "${reports[@]}"
```

**Safeguards:**

| Requirement | How |
| --- | --- |
| Docker missing → fail | `docker version` / `docker info` step; and the fixture throws, which fails every test |
| Skipped test → fail | `xunit.runner.json`: `"failSkips": true`. Verified locally in a scratch project: with `false`, `Passed! … Skipped: 1`, exit 0; with `true`, the skipped test is reported as `Failed`, exit 1 |
| Zero, skipped or failed tests, or a missing report → fail (both jobs) | `.github/scripts/check_trx.py` requires every report to exist, with `total > 0` and `executed == passed == total`. No counts are hard-coded. I checked it against real TRX files from a scratch xUnit v3 project. A skipped test appears as `total="2" executed="1"` with `notExecuted="0"`, and a filter that matches nothing still writes `total="0"` with exit code 0. The script **accepted** a valid report and the three real fast reports. It **rejected** each of these: skipped, failed, zero tests, a missing file, invalid XML, a report with no counters, no arguments, and a valid report together with a skipped one |
| New test project not run | "Check every test project is run" compares `QuotesApi.slnx` with the two project lists |
| Bounded time, no premature hang kill | The fast job keeps its 20-minute timeout and 5-minute hang timeout. The SQL Server job (35 minutes) works like this: it **pulls the pinned image first** in its own 10-minute step, after checking that the reference equals `SqlServerContainerFixture.Image`. The test step has a 20-minute timeout and `--blame-hang-timeout 10m`. That is above the fixture's own 8-minute start-up limit, so a slow but valid start-up is reported by the fixture rather than killed as a hang |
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
| Release build, whole solution, `--no-incremental` | **0 warnings, 0 errors**, 5 projects including `Quotes.Tests.SqlServer` (4.05 s) |
| "Check every test project is run" (same script as CI) | OK |
| `Quotes.Tests.Unit` | 184 passed, 0 failed, 0 skipped (177 + 7 refresh-recovery tests, section 17) |
| `Tests.Domain` | 26 passed, 0 failed, 0 skipped |
| `Quotes.Tests.Integration` | 305 passed, 0 failed, 0 skipped (15 s test run) |
| Total Docker-free | **515 passed**: the 481-test baseline + 27 Docker-free tests from the review corrections (11 + 13 provider and connection-string cases, 3 provider-isolation cases) + 7 unit tests for the refresh fix. The three test steps took 28.91 s |
| Three repeated integration runs (before the refresh fix) | 305/305 each; 17.03 s, 17.41 s, 16.68 s wall |
| `dotnet list package --vulnerable --include-transitive` | no vulnerable packages in any of the 5 projects |
| `check_trx.py` on the three reports | passed (exit 0) |
| `Quotes.Tests.SqlServer` discovery (`--list-tests`) | 17 tests, no Docker access (3.18 s) |
| SQL Server runtime | CI only (section 12) |

The local commands never start the SQL Server fixture: they do not run that project, and this machine has no Docker to start it with.

## 12. CI verification

**CI run #13 (PR #14, commit `c1b4b8d`), as reported from GitHub Actions:**

| Job | Result |
| --- | --- |
| `build-and-test` (Docker-free suites) | passed |
| `sqlserver-integration` (real SQL Server 2022) | 17 total, **16 passed, 1 failed**, 0 skipped; 23 s test duration |

The failing test was `SqlServerRefreshTokenTests.Refresh_SameTokenThreeTimesConcurrently_OneSucceedsTheOthersAre401AndNoActiveTokenRemains` (`SqlServerRefreshTokenTests.cs:108`):

- expected statuses: `200, 401, 401`;
- actual statuses: `200, 401, 409`.

This was the case predicted in section 8. The other 16 tests passed on real SQL Server, including the duplicate-item 409 (H1) and the two-request refresh (H2).

**CI run #16 (PR #14), after the fix in section 17, as reported from GitHub Actions: Success.**

| Item | Result |
| --- | --- |
| Overall status | **Success**, 1 min 31 s total |
| `build-and-test`: Build and test (.NET 10, Release) | **passed**, 1 min 15 s |
| `sqlserver-integration`: SQL Server 2022 integration tests (Testcontainers) | **passed**, 1 min 28 s |
| Artifacts | 2 (the TRX reports of the two jobs) |

The run was the first after the branch head moved to `23da02a`, the only commit pushed after run #13. I did not read the run's commit or its reports myself.

**The previously failing three-request regression test now passes in CI.** It is unchanged since run #13: it still expects `200, 401, 401`, the persisted family state, and the same `Arm(3, 2)` gate. The job could not pass otherwise, because the `dotnet test` step fails on any failed test.

**What the green run confirms, and what it does not.** I could not open the TRX artifacts here (no GitHub CLI and a private repository), so the per-test counters are **expected**, not read from the reports:

| | Expected (from the code at `23da02a`) | Confirmed by the workflow passing |
| --- | --- | --- |
| `build-and-test` | Unit 184, Domain 26, SQLite integration 305 = 515 (the same numbers as the local run in section 11) | every report exists, more than zero tests, all executed, none skipped, none failed (`check_trx.py`) |
| `sqlserver-integration` | 17 (the number `--list-tests` discovers) | the same `check_trx.py` conditions on the SQL Server report |

The exact counts can be confirmed by opening the run's two artifacts.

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
- Setting `Database:Provider=SqlServer` without a valid connection string naming a non-system database: startup stops with a clear message.
- Catching the family-revocation conflict and returning 401 without re-reading and committing: a request could report reuse as handled while a descendant token is still active. The unit tests in section 17 fail.
- Removing the `UseSetting` pins from `QuotesApiFactory`: a developer's `Database__Provider=SqlServer` would redirect the SQLite tests. `SqliteProviderIsolationTests` fails.
- Running `dotnet ef migrations add --context QuoteDbContext` without `-- --Database:Provider=Sqlite` on a machine where `Database__Provider=SqlServer` is set: the tools resolve the SQL Server context.

## 15. Known limitations

- **SQL Server tests run only in CI.** Locally the SQL Server project is only compiled and discovered, plus the probes and the Docker-free registration tests described above. They passed in CI run #16 (section 12); the per-test counters there are expected values, not read from the reports.
- The SQL Server job pulls about 1.5 GB per run (no image cache on GitHub-hosted runners).
- Running production on SQL Server (server, credentials, backups, `Encrypt` settings) is out of scope. The API can be configured for it, but no deployment configuration is committed.
- The Testcontainers connection string sets `TrustServerCertificate=True`. That is acceptable only for the throwaway local container; production connection strings come from configuration.
- The SQL Server migration history starts at `InitialSqlServer`. An existing SQLite database cannot be "upgraded" to SQL Server; moving data would be a separate migration task.
- With SQL Server's case-insensitive collation, the unique `Users.Email` index treats case variants as equal. That matches `NormalizeEmail`, but non-ASCII case rules can differ between `ToLowerInvariant` and the collation (not exercised: there is no sign-up endpoint).
- Entra ID tests run on SQLite only (no database-specific behaviour).
- `dotnet ef` reports tools version 10.0.15 against runtime 10.0.16 (a warning only; generation and listing worked).
- The refresh-recovery fix (section 17) is verified by unit tests, the SQLite suite and the green SQL Server job in CI run #16. That job ran each test once: one deterministic interleaving, not a stress test.
- Recovery is bounded at 3 attempts. Under contention that outlasts them, the request still fails with 409 (never a false 401). Each conflict means another request committed a change to the same family, so this needs sustained parallel abuse of one leaked token.
- The image pull step and Testcontainers' "pull only if missing" policy should make the fixture find the pulled image. If Testcontainers did not match the `tag@digest` reference, it would pull again; the layers are already present, so that pull would only be slower, not wrong. Confirmed only by a real CI run.

## 16. Review corrections (independent review of `b96b53b`, CONDITIONAL PASS)

| Finding | Resolution | Evidence (local unless marked CI) |
| --- | --- | --- |
| **H1** SQLite factory could be redirected by machine configuration | `QuotesApiFactory` pins `Database:Provider=Sqlite` and its connection string with `UseSetting` (section 6) | The new test failed before the fix (the unfixed factory tried to open a SQL Server connection) and passes after it. Removing either `UseSetting` makes the tests fail again |
| **M1** Three-way refresh concurrency | Bounded multi-group `ConcurrentSaveGate`, plus a three-request SQL Server test of the worst case | Gate grouping probed locally. **CI #13: failed with one 409, as predicted**; fixed in section 17; **CI #16: passed** |
| **M2** SQL Server connection-string validation | `SqlConnectionStringBuilder` parse; the database name must be explicit and not `master`/`model`/`msdb`/`tempdb` (any case); sanitized errors; the string itself is passed on unchanged | 13 new Docker-free cases: missing name ×3, system names ×6, malformed ×3 (the sentinel password is absent from the exception, and there is no inner exception), and a valid string with options preserved |
| **M3** Fast CI report validation | `check_trx.py` takes several reports, and missing or invalid reports fail; new "Check test reports" step | Real valid and invalid TRX inputs (section 10) |
| **L1** Start-up versus hang timeout | Image pulled first (10-minute step, guarded to equal the fixture constant); hang timeout 10 minutes, above the 8-minute start-up limit; test step 20 minutes, job 35 minutes | YAML parsed; the image guard matches and detects a changed reference |
| **L2** Cleanup replacing a start-up failure | Original exception rethrown; if cleanup also fails, an `AggregateException` holds both (start-up first) | Code review; cannot be triggered locally without Docker |
| **L3** Floating EF Core versions | `Design`, `Sqlite` and `SqlServer` pinned to 10.0.16; no other project references EF Core directly | Restore and clean build succeeded; every project resolves 10.0.16; migration listing per context unchanged |
| **L4** Migration documentation | Both commands name their provider; the SQL Server command uses `Database=QuotesApiDesignTime`; collation wording corrected | `dotnet ef dbcontext info`, `migrations list` and `has-pending-model-changes` for both contexts with a hostile `Database__Provider` environment variable (section 4) |

## 17. Fix: refresh-token reuse under SQL Server concurrency (after CI #13)

**Root cause.** The trace below follows `RefreshTokenService` with three concurrent refreshes of token t1:

1. **Initial rotation.** Each request opens a transaction (`BeginWriteTransactionAsync`; READ COMMITTED on SQL Server, so nothing is locked up front) and reads t1 as active. Request A rotates t1 to t2 and commits.
2. **First conflict.** B's and C's rotation `UPDATE ... WHERE RevokedAt IS NULL` waits for A's row lock, then matches no row. EF Core throws `DbUpdateConcurrencyException`, because `RevokedAt` is a concurrency token (`QuoteDbContext`). `TryRotateAsync` rolls back; `RotateAsync` discards tracked entities and retries once.
3. **Retry and reuse detection.** B and C both re-read t1, see `WasReplaced`, load the family, and both find t2 active.
4. **Second conflict.** Both revoke t2. B's `UPDATE` commits; C's waits for it, matches no row, and throws a second `DbUpdateConcurrencyException`, now inside the retry. Nothing above it caught that exception, so `ExceptionMiddleware` mapped it to **409** (`DbUpdateConcurrencyException => 409 Conflict`).

The family was fully revoked by B, so no active token remained. C's response broke the refresh contract that every failure is the same 401.

**Why SQLite never showed it.** On SQLite, `BeginWriteTransactionAsync` starts with `BEGIN IMMEDIATE`, which takes the database write lock **before** the token is read (`RefreshTokenRepository`). Concurrent refreshes are serialized: a later request reads only after the earlier one commits. So it never reads stale state, and neither the rotation nor the family revocation can conflict. SQL Server READ COMMITTED allows the stale reads, and the `RevokedAt` token detects them at `UPDATE` time. Concurrency behaviour must be tested on each real provider.

**Correction (smallest targeted change, `RefreshTokenService` only).** Only a conflict **while revoking a family after reuse detection** is recovered. It is caught inside the reuse branch, the transaction is rolled back, and it is rethrown as a private `FamilyRevocationConflictException` carrying only the user id and family id. That type is not a `DbUpdateConcurrencyException`, so the existing single rotation retry can never catch it:

```csharp
if (token.WasReplaced)
{
    int revoked;
    try
    {
        revoked = await RevokeFamilyAsync(token.FamilyId, now, ct);
        await transaction.CommitAsync(ct);
    }
    catch (DbUpdateConcurrencyException ex)
    {
        // Only a conflict while revoking the family is recovered (in
        // RotateAsync); a conflict while rotating keeps its existing handling.
        await transaction.RollbackAsync(CancellationToken.None);
        throw new FamilyRevocationConflictException(token.UserId, token.FamilyId, ex);
    }

    LogReuseDetected(token.UserId, revoked, token.FamilyId);
    return null;
}
```

`RotateAsync` handles it outside the rotation retry, after the failed transaction is rolled back and disposed:

```csharp
// Returns null for every failure (unknown, expired, revoked, reused), so the
// caller gives one answer and reveals nothing about which case it was.
public async Task<RefreshTokenRotation?> RotateAsync(string rawToken, CancellationToken ct)
{
    var hash = TokenService.HashRefreshToken(rawToken);

    try
    {
        try
        {
            return await TryRotateAsync(hash, ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Another write changed the token between our read and our update.
            // The transaction has been rolled back. Read the token again from the
            // database: if it was replaced meanwhile, this second attempt runs reuse
            // detection and revokes the family.
            _repository.DiscardChanges();
            return await TryRotateAsync(hash, ct);
        }
    }
    catch (FamilyRevocationConflictException conflict)
    {
        // Reuse was detected, but revoking the family conflicted with another
        // transaction that revoked part of it at the same moment (SQL Server READ
        // COMMITTED; on SQLite the write lock prevents this). That transaction has
        // been rolled back. Finish the revocation from fresh database state before
        // reporting the reuse.
        _repository.DiscardChanges();
        var revoked = await RevokeFamilyAfterConflictAsync(conflict.FamilyId, ct);
        LogReuseDetected(conflict.UserId, revoked, conflict.FamilyId);
        return null;
    }
}
```

Recovery uses a new transaction per attempt and re-reads the family from the database:

```csharp
// Each attempt runs in a new transaction and re-reads the family, then revokes what is
// still active. When another request has already revoked everything, the attempt
// saves nothing and commits: the revocation is idempotent. Any exception other than a
// concurrency conflict propagates at once; `await using` rolls the transaction back.
private async Task<int> RevokeFamilyAfterConflictAsync(Guid familyId, CancellationToken ct)
{
    for (var attempt = 1; ; attempt++)
    {
        ct.ThrowIfCancellationRequested();
        await using var transaction = await _repository.BeginWriteTransactionAsync(ct);
        try
        {
            var revoked = await RevokeFamilyAsync(familyId, _clock.UtcNow, ct);
            await transaction.CommitAsync(ct);
            return revoked;
        }
        catch (DbUpdateConcurrencyException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            if (attempt == FamilyRevocationAttempts)
                throw;

            _repository.DiscardChanges();
        }
    }
}
```

**Retry and transaction behaviour:**

- **Failed transaction:** rolled back explicitly (`RollbackAsync(CancellationToken.None)`, so a cancelled request still rolls back), then disposed. `DiscardChanges()` forgets the stale tracked tokens before the re-read.
- **Each recovery attempt:** opens a fresh transaction, re-reads the family, revokes what is still active, and commits.
  - If another request already revoked everything, the attempt saves nothing and commits: idempotent, and earlier `RevokedAt` values are kept.
  - Reuse is logged and reported (401) **only after** that commit.
- **Bounded:** at most 3 attempts (`FamilyRevocationAttempts`). After the last conflict the exception propagates as before (409). Reuse is never reported as handled without a committed revocation.
- **Cancellation:** checked before each attempt and passed to every database call.
- **Unexpected database errors:** any exception that is not `DbUpdateConcurrencyException` (for example a deadlock or a lost connection) propagates immediately, with no recovery. `await using` rolls back the open transaction.
- **Unchanged:**
  - the `RevokedAt` concurrency token;
  - isolation levels;
  - the single retry of a rotation conflict;
  - `ExceptionMiddleware`'s global 409 mapping;
  - no `EnableRetryOnFailure`;
  - no in-process lock.

**Security invariants preserved:**

- **One rotation:** the same token is rotated successfully once. The recovery path never rotates and never adds a token.
- **No duplicate replacements:** a losing request's replacement exists only in its rolled-back transaction.
- **No active token after reported reuse:** the 401 for reuse comes only after a committed transaction that observed no active token left in the family.
- **Atomicity:** every write still happens inside one transaction, rolled back on failure.
- **Safe logs:** ids only, never tokens or hashes.
- **SQLite:** behaviour is unchanged; the 305 SQLite integration tests pass.

**Tests.**

- **The SQL Server test is unchanged:** it still expects `200, 401, 401`, the persisted family state, and the same `Arm(3, 2)` gate.
- **The existing unit test `RotateAsync_ConcurrencyConflictOnTheRetryToo_PropagatesAfterRollingBackBothTransactions` is unchanged and still passes.** Its second conflict happens while *rotating* (the token is still active on the retry), and that contract did not change: it still propagates.

Seven new unit tests in `RefreshTokenServiceTests`:

| Test | Verifies |
| --- | --- |
| `RotateAsync_ReuseRevocationConflictsAndTheFamilyIsAlreadyRevoked_CommitsIdempotentlyAndReturnsNull` | Conflict; the re-read family is already revoked. The first transaction is rolled back and disposed, recovery commits, the other request's `RevokedAt` is kept, and "Revoked 0" is logged once |
| `RotateAsync_ReuseRevocationConflictsAndATokenIsStillActive_RevokesItInAFreshTransaction` | The token still active on the re-read is revoked and committed in the recovery transaction |
| `RotateAsync_RotationConflictThenReuseRevocationConflict_RecoversWithoutADuplicateReplacement` | The exact CI sequence: rotation conflict, reuse, revocation conflict, recovery. One `Add`, never committed; the two failed transactions are rolled back; three transactions in all |
| `RotateAsync_ReuseRevocationKeepsConflicting_PropagatesTheConflictAfterTheBoundWithoutReportingReuse` | After 1 + 3 conflicts, `DbUpdateConcurrencyException` propagates (409). Every transaction is rolled back and disposed, none committed, and no reuse is logged |
| `RotateAsync_CancelledAfterAReuseRevocationConflict_StopsBeforeStartingRecovery` | Cancellation stops recovery before a new transaction is opened |
| `RotateAsync_ReuseRevocationFailsWithAnotherDatabaseError_PropagatesWithoutRecovery` | A non-concurrency `DbUpdateException` is not recovered |
| `RotateAsync_RecoveryFailsWithAnotherDatabaseError_PropagatesAndRollsBackByDisposal` | A different error during recovery stops further attempts; nothing is committed and the transaction is disposed |

**Mutation checks (local, restored afterwards):**

- With recovery made to return 401 without revoking anything, 6 of the new tests failed.
- With the reuse-path catch widened to every `DbUpdateException`, the "another database error" test failed.

**SQL Server verification:** the unchanged three-request test passed in CI run #16 (section 12).
