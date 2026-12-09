using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QuotesApi.Data;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class QuoteOwnerMigrationTests : IDisposable
{
    private const string MigrationBeforeOwner = "20261208114615_AddRefreshTokens";

    // Migrate to exactly this migration, so later migrations do not change what this test checks.
    private const string AddQuoteOwnerMigration = "20261209062953_AddQuoteOwner";

    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"QuotesApi.QuoteOwnerMigrationTests-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddQuoteOwner_KeepsExistingRowsAndLeavesTheirOwnerEmpty()
    {
        const string version = "0b7e7f53-5c1e-4c2f-9d55-0d6a7b9a1c11";
        const string addedAt = "2026-01-02 03:04:05+00:00";
        const string expires = "2026-01-09 00:00:00+00:00";

        await using (var db = CreateContext())
        {
            // Build the database as it was before this change, then add "existing" rows.
            await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeOwner, Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Quotes (Id, Author, Text, IsDeleted) VALUES (1, 'Ada', 'Active quote', 0), (2, 'Bob', 'Deleted quote', 1)", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Collections (Id, Name, OwnerId, Version) VALUES (1, 'Favourites', 42, {version})", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt) VALUES (1, 1, {addedAt})", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Users (Id, Email, PasswordHash) VALUES (7, 'ada@example.test', 'hash-1')", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO RefreshTokens (Token, UserId, FamilyId, ExpiresAt) VALUES ('hash-a', 7, 'f1', {expires})", Ct);
        }

        var before = await ReadAllRowsAsync();

        await using (var db = CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(AddQuoteOwnerMigration, Ct);
            Assert.Contains("AddQuoteOwner", (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
        }

        // Every existing value is unchanged.
        Assert.Equal(before, await ReadAllRowsAsync());

        await using (var db = CreateContext())
        {
            // Existing quotes have no owner; the column accepts owner keys for new quotes.
            var owners = await db.Database
                .SqlQuery<string?>($"SELECT OwnerId AS Value FROM Quotes ORDER BY Id")
                .ToListAsync(Ct);
            Assert.Equal([null, null], owners);

            var quotes = await db.Quotes.IgnoreQueryFilters().OrderBy(q => q.Id).ToListAsync(Ct);
            Assert.All(quotes, quote => Assert.False(quote.IsOwnedBy("internal:7")));
        }
    }

    [Fact]
    public async Task AddQuoteOwner_CanBeRolledBack()
    {
        await using var db = CreateContext();
        await db.GetService<IMigrator>().MigrateAsync(AddQuoteOwnerMigration, Ct);
        await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeOwner, Ct);

        var columns = await db.Database
            .SqlQuery<string>($"SELECT name AS Value FROM pragma_table_info('Quotes')")
            .ToListAsync(Ct);
        Assert.DoesNotContain("OwnerId", columns);
    }

    private async Task<List<string>> ReadAllRowsAsync()
    {
        await using var db = CreateContext();
        var rows = new List<string>();
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT Id || '|' || Author || '|' || Text || '|' || IsDeleted AS Value FROM Quotes ORDER BY Id").ToListAsync(Ct));
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT 'collection|' || Id || '|' || Name || '|' || OwnerId || '|' || Version AS Value FROM Collections").ToListAsync(Ct));
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT 'item|' || CollectionId || '|' || QuoteId || '|' || AddedAt AS Value FROM CollectionItems").ToListAsync(Ct));
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT 'user|' || Id || '|' || Email || '|' || PasswordHash AS Value FROM Users").ToListAsync(Ct));
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT 'token|' || Token || '|' || UserId || '|' || FamilyId || '|' || ExpiresAt AS Value FROM RefreshTokens").ToListAsync(Ct));
        return rows;
    }

    private QuoteDbContext CreateContext()
    {
        var connection = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false };
        var options = new DbContextOptionsBuilder<QuoteDbContext>()
            .UseSqlite(connection.ToString())
            .Options;
        return new QuoteDbContext(options);
    }

    public void Dispose() => File.Delete(_databasePath);
}
