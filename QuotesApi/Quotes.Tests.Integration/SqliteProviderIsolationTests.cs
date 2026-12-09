using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using Xunit;

namespace Quotes.Tests.Integration;

// These tests set process-wide environment variables, so their collection never runs in
// parallel with any other test: no other host can observe the sentinel values.
[CollectionDefinition(nameof(ProcessEnvironmentCollection), DisableParallelization = true)]
public sealed class ProcessEnvironmentCollection;

// QuotesApiFactory must always run the API on its own SQLite database, whatever the
// developer's machine configures. Database:Provider is read while Program registers
// services, before the factory's ConfigureAppConfiguration removes environment variables
// and User Secrets, so the factory pins the provider and connection string with UseSetting.
[Collection(nameof(ProcessEnvironmentCollection))]
public sealed class SqliteProviderIsolationTests
{
    // Harmless sentinels: a reserved .invalid host name (never resolves) and a database
    // name that exists nowhere. A redirected factory would fail to start, not connect.
    private const string SentinelSqlServer =
        "Server=sentinel-host.invalid;Database=SentinelNotARealDatabase;Connect Timeout=1";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DefaultFactory_ResolvesExactlyQuoteDbContextOnItsIsolatedDatabase()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();
        using var client = factory.CreateClient();

        // Act + Assert
        await AssertUsesIsolatedSqliteAsync(factory, factory.Services);
    }

    [Theory]
    [InlineData("Testing")]
    [InlineData("Development")] // the environment in which ASP.NET Core also loads User Secrets
    public async Task ConflictingSqlServerEnvironmentVariables_CannotRedirectTheFactory(string environment)
    {
        // Arrange
        var previousProvider = Environment.GetEnvironmentVariable("Database__Provider");
        var previousConnection = Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        Environment.SetEnvironmentVariable("Database__Provider", "SqlServer");
        Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", SentinelSqlServer);
        try
        {
            await using var factory = new QuotesApiFactory();
            using var app = factory.WithWebHostBuilder(builder => builder.UseEnvironment(environment));

            // Act
            using var client = app.CreateClient();
            using var response = await client.GetAsync("/api/quotes", Ct);

            // Assert
            response.IsSuccessStatusCode.Should().BeTrue();
            await AssertUsesIsolatedSqliteAsync(factory, app.Services);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Database__Provider", previousProvider);
            Environment.SetEnvironmentVariable("ConnectionStrings__DefaultConnection", previousConnection);
        }
    }

    private static async Task AssertUsesIsolatedSqliteAsync(QuotesApiFactory factory, IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();

        db.GetType().Should().Be<QuoteDbContext>("exactly the SQLite context, not SqlServerQuoteDbContext");
        db.Database.ProviderName.Should().Be("Microsoft.EntityFrameworkCore.Sqlite");
        db.Database.GetConnectionString().Should().Be(factory.DatabaseConnectionString);
        services.GetRequiredService<IConfiguration>().GetConnectionString("DefaultConnection")
            .Should().Be(factory.DatabaseConnectionString, "the host's own setting is the test database too");

        // The open connection really is this factory's in-memory database: SQLite reports
        // no file for it, and a table created through it is visible to the factory's own
        // connection string.
        await db.Database.OpenConnectionAsync(Ct);
        var file = await db.Database
            .SqlQueryRaw<string>("SELECT file AS Value FROM pragma_database_list WHERE name = 'main'")
            .SingleAsync(Ct);
        file.Should().BeEmpty();
        new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource
            .Should().MatchRegex("^quotes-[0-9a-f]{32}$");
        (await db.Quotes.CountAsync(Ct)).Should().Be(0, "the isolated database starts empty");
    }
}
