using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using Xunit;

namespace Quotes.Tests.Integration;

// The test host runs the API's real startup, which calls Database.MigrateAsync on the
// isolated SQLite database (in-memory by default; no EnsureCreated). These tests check the result through the
// host's own DbContext. The per-migration data tests (QuoteMigrationTests and others)
// cover what each migration does to existing rows.
public sealed class DatabaseMigrationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Startup_FreshIsolatedDatabase_AppliesEveryMigrationAndLeavesNonePending()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();

        // Act
        using var client = factory.CreateClient(); // starts the host, which migrates
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var applied = (await db.Database.GetAppliedMigrationsAsync(Ct)).ToList();
        var pending = await db.Database.GetPendingMigrationsAsync(Ct);

        // Assert
        // No hard-coded count or name: a new migration must not require editing this test.
        applied.Should().NotBeEmpty();
        applied.Should().Equal(db.Database.GetMigrations(), "every migration in the assembly is applied, in order");
        pending.Should().BeEmpty();
    }

    [Fact]
    public async Task Startup_FreshIsolatedDatabase_CreatesTheMigratedTablesAndHistory()
    {
        // Arrange
        await using var factory = new QuotesApiFactory();

        // Act
        using var client = factory.CreateClient();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var tables = await db.Database
            .SqlQueryRaw<string>("SELECT name AS Value FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%'")
            .ToListAsync(Ct);

        // Assert: __EFMigrationsHistory and __EFMigrationsLock (EF Core's migration lock)
        // are created by the migrator; EnsureCreated would create neither
        tables.Should().BeEquivalentTo(
        [
            "__EFMigrationsHistory", "__EFMigrationsLock",
            "Quotes", "Collections", "CollectionItems", "Users", "RefreshTokens",
            "ProcessedMessages", "AuditLogEntries", "AuthorQuoteCounts", "OutboxMessages"
        ]);
    }
}
