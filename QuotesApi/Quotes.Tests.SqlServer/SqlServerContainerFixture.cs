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
