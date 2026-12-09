using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QuotesApi.Data;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class RefreshTokenMigrationTests : IDisposable
{
    private const string MigrationBeforeRefreshTokens = "20261208090711_AddUsers";

    // Migrate to exactly this migration, so later migrations (such as AddQuoteOwner)
    // do not change what this test checks.
    private const string AddRefreshTokensMigration = "20261208114615_AddRefreshTokens";

    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"QuotesApi.RefreshTokenMigrationTests-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddRefreshTokens_KeepsExistingQuotesCollectionsAndUsersUnchanged()
    {
        const string version = "0b7e7f53-5c1e-4c2f-9d55-0d6a7b9a1c11";
        const string addedAt = "2026-01-02 03:04:05+00:00";

        await using (var db = CreateContext())
        {
            // Build the database as it was before this change, then add "existing" rows.
            await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeRefreshTokens, Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Quotes (Id, Author, Text, IsDeleted) VALUES (1, 'Ada', 'Active quote', 0), (2, 'Bob', 'Deleted quote', 1)", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Collections (Id, Name, OwnerId, Version) VALUES (1, 'Favourites', 42, {version})", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt) VALUES (1, 1, {addedAt})", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Users (Id, Email, PasswordHash) VALUES (7, 'ada@example.test', 'hash-1')", Ct);
        }

        var before = await ReadExistingDataAsync();

        await using (var db = CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(AddRefreshTokensMigration, Ct);
            Assert.Contains("AddRefreshTokens", (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
        }

        Assert.Equal(before, await ReadExistingDataAsync());
        Assert.Equal(
        [
            "1|Ada|Active quote|0", "2|Bob|Deleted quote|1", $"collection|1|Favourites|42|{version}",
            $"item|1|1|{addedAt}", "user|7|ada@example.test|hash-1"
        ], before);

        await using (var db = CreateContext())
        {
            Assert.Equal(0, await db.RefreshTokens.CountAsync(Ct));

            const string expires = "2026-01-09 00:00:00+00:00";
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO RefreshTokens (Token, UserId, FamilyId, ExpiresAt) VALUES ('hash-a', 7, 'f1', {expires})", Ct);

            // Each token hash is unique.
            var duplicate = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlAsync(
                $"INSERT INTO RefreshTokens (Token, UserId, FamilyId, ExpiresAt) VALUES ('hash-a', 7, 'f2', {expires})", Ct));
            Assert.Contains("UNIQUE constraint failed: RefreshTokens.Token", duplicate.Message);

            // A token must belong to an existing user.
            var orphan = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlAsync(
                $"INSERT INTO RefreshTokens (Token, UserId, FamilyId, ExpiresAt) VALUES ('hash-b', 999, 'f3', {expires})", Ct));
            Assert.Contains("FOREIGN KEY constraint failed", orphan.Message);

            // Deleting a user deletes their refresh tokens.
            await db.Database.ExecuteSqlAsync($"DELETE FROM Users WHERE Id = 7", Ct);
            Assert.Equal(0, await db.RefreshTokens.CountAsync(Ct));
        }
    }

    // Every existing row as text, read with raw SQL so the comparison does not
    // depend on the EF Core model or its query filters.
    private async Task<List<string>> ReadExistingDataAsync()
    {
        await using var db = CreateContext();
        var quotes = await db.Database.SqlQuery<string>(
            $"SELECT Id || '|' || Author || '|' || Text || '|' || IsDeleted AS Value FROM Quotes ORDER BY Id").ToListAsync(Ct);
        var collections = await db.Database.SqlQuery<string>(
            $"SELECT 'collection|' || Id || '|' || Name || '|' || OwnerId || '|' || Version AS Value FROM Collections ORDER BY Id").ToListAsync(Ct);
        var items = await db.Database.SqlQuery<string>(
            $"SELECT 'item|' || CollectionId || '|' || QuoteId || '|' || AddedAt AS Value FROM CollectionItems ORDER BY CollectionId, QuoteId").ToListAsync(Ct);
        var users = await db.Database.SqlQuery<string>(
            $"SELECT 'user|' || Id || '|' || Email || '|' || PasswordHash AS Value FROM Users ORDER BY Id").ToListAsync(Ct);
        return [.. quotes, .. collections, .. items, .. users];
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
