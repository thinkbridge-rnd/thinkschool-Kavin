using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// The provider, the migrations and the isolation every other SQL Server test relies on.
public sealed class SqlServerInfrastructureTests(SqlServerContainerFixture sqlServer)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Startup_SqlServerProvider_ResolvesSqlServerContextConnectedToSqlServer2022()
    {
        // Arrange
        await using var factory = new SqlServerApiFactory(sqlServer);
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();

        // Act
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var majorVersion = await db.Database
            .SqlQueryRaw<int>("SELECT CAST(SERVERPROPERTY('ProductMajorVersion') AS int) AS Value")
            .SingleAsync(Ct);
        var databaseName = await db.Database.SqlQueryRaw<string>("SELECT DB_NAME() AS Value").SingleAsync(Ct);

        // Assert
        db.Should().BeOfType<SqlServerQuoteDbContext>();
        db.Database.ProviderName.Should().Be("Microsoft.EntityFrameworkCore.SqlServer");
        majorVersion.Should().Be(16, "SQL Server 2022 is version 16");
        databaseName.Should().Be(factory.DatabaseName);
    }

    [Fact]
    public async Task Startup_SqlServerProvider_AppliesEverySqlServerMigrationWithNoPendingModelChanges()
    {
        // Arrange
        await using var factory = new SqlServerApiFactory(sqlServer);
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();

        // Act
        var applied = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();
        var pending = await db.Database.GetPendingMigrationsAsync(Ct);
        var tables = await db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM sys.tables")
            .ToListAsync(Ct);

        // Assert: the SQL Server set only (bound to SqlServerQuoteDbContext), never the
        // SQLite migrations, and the model matches the latest SQL Server snapshot.
        applied.Should().NotBeEmpty();
        applied.Should().Equal(db.Database.GetMigrations(), "every SQL Server migration is applied, in order");
        applied.Should().NotContain(migration => migration.EndsWith("_InitialCreate"), "the SQLite history is separate");
        pending.Should().BeEmpty();
        db.Database.HasPendingModelChanges().Should().BeFalse();
        // No __EFMigrationsLock table: on SQL Server EF Core locks with sp_getapplock.
        tables.Should().BeEquivalentTo(
            "__EFMigrationsHistory", "Quotes", "Collections", "CollectionItems", "Users", "RefreshTokens",
            "ProcessedMessages", "AuditLogEntries", "AuthorQuoteCounts", "OutboxMessages");
    }

    [Fact]
    public async Task Database_TwoFactories_UseSeparateCatalogsAndDoNotShareData()
    {
        // Arrange
        await using var first = new SqlServerApiFactory(sqlServer);
        await using var second = new SqlServerApiFactory(sqlServer);
        using var firstClient = await first.CreateAuthenticatedClientAsync("first@example.test", Ct);
        using var secondClient = await second.CreateAuthenticatedClientAsync("second@example.test", Ct);

        // Act
        using var created = await firstClient.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("Ada", "Only in the first database."), Ct);
        var secondQuotes = await secondClient.GetFromJsonAsync<List<QuoteResponse>>("/api/quotes", Ct);

        // Assert
        created.StatusCode.Should().Be(HttpStatusCode.Created);
        first.DatabaseName.Should().NotBe(second.DatabaseName);
        secondQuotes.Should().BeEmpty();
        (await first.WithDbContextAsync(db => db.Users.Select(user => user.Email).ToListAsync(Ct)))
            .Should().Equal("first@example.test");
    }

    [Fact]
    public async Task Database_AfterTheFactoryIsDisposed_IsDropped()
    {
        // Arrange
        var factory = new SqlServerApiFactory(sqlServer);
        using (var client = factory.CreateClient())
        {
            (await sqlServer.DatabaseExistsAsync(factory.DatabaseName, Ct)).Should().BeTrue();
        }

        // Act
        await factory.DisposeAsync();

        // Assert
        (await sqlServer.DatabaseExistsAsync(factory.DatabaseName, Ct)).Should().BeFalse();
    }

    [Fact]
    public async Task Database_StartupFailsBeforeTheMigration_DisposeStillSucceedsAndLeavesNoDatabase()
    {
        // Arrange: an unknown provider value stops startup before any database exists
        var factory = new SqlServerApiFactory(sqlServer);
        var derived = factory.WithWebHostBuilder(builder => builder.UseSetting("Database:Provider", "Unknown"));
        var startup = () => derived.CreateClient();

        // Act
        startup.Should().Throw<InvalidOperationException>().WithMessage("*Database:Provider*");
        var dispose = async () => await factory.DisposeAsync();

        // Assert
        await dispose.Should().NotThrowAsync();
        (await sqlServer.DatabaseExistsAsync(factory.DatabaseName, Ct)).Should().BeFalse();
    }
}
