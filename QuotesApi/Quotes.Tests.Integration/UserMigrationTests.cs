using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QuotesApi.Data;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class UserMigrationTests : IDisposable
{
    private const string MigrationBeforeUsers = "20261208064556_AddQuoteSoftDelete";

    // Migrate to exactly this migration, so later migrations do not change what this test checks.
    private const string AddUsersMigration = "20261208090711_AddUsers";

    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"QuotesApi.UserMigrationTests-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddUsers_KeepsExistingQuotesAndCollectionsUnchanged()
    {
        const string version = "0b7e7f53-5c1e-4c2f-9d55-0d6a7b9a1c11";
        const string addedAt = "2026-01-02 03:04:05+00:00";

        await using (var db = CreateContext())
        {
            // Build the database as it was before this change, then add "existing" rows.
            await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeUsers, Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Quotes (Id, Author, Text, IsDeleted) VALUES (1, 'Ada', 'Active quote', 0), (2, 'Bob', 'Deleted quote', 1)", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Collections (Id, Name, OwnerId, Version) VALUES (1, 'Favourites', 42, {version})", Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt) VALUES (1, 1, {addedAt})", Ct);
        }

        var before = await ReadExistingDataAsync();

        await using (var db = CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(AddUsersMigration, Ct);
            Assert.Contains("AddUsers", (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
        }

        Assert.Equal(before, await ReadExistingDataAsync());
        Assert.Equal(
            ["1|Ada|Active quote|0", "2|Bob|Deleted quote|1", $"collection|1|Favourites|42|{version}", $"item|1|1|{addedAt}"],
            before);

        await using (var db = CreateContext())
        {
            Assert.Equal(0, await db.Users.CountAsync(Ct));

            // The unique index on the (normalized) email rejects a second identical email.
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Users (Email, PasswordHash) VALUES ('ada@example.test', 'hash-1')", Ct);
            var duplicate = await Assert.ThrowsAsync<SqliteException>(() => db.Database.ExecuteSqlAsync(
                $"INSERT INTO Users (Email, PasswordHash) VALUES ('ada@example.test', 'hash-2')", Ct));
            Assert.Contains("UNIQUE constraint failed: Users.Email", duplicate.Message);
        }
    }

    // Every quote, collection and collection item as text, read with raw SQL so the
    // comparison does not depend on the EF Core model or its query filters.
    private async Task<List<string>> ReadExistingDataAsync()
    {
        await using var db = CreateContext();
        var quotes = await db.Database.SqlQuery<string>(
            $"SELECT Id || '|' || Author || '|' || Text || '|' || IsDeleted AS Value FROM Quotes ORDER BY Id").ToListAsync(Ct);
        var collections = await db.Database.SqlQuery<string>(
            $"SELECT 'collection|' || Id || '|' || Name || '|' || OwnerId || '|' || Version AS Value FROM Collections ORDER BY Id").ToListAsync(Ct);
        var items = await db.Database.SqlQuery<string>(
            $"SELECT 'item|' || CollectionId || '|' || QuoteId || '|' || AddedAt AS Value FROM CollectionItems ORDER BY CollectionId, QuoteId").ToListAsync(Ct);
        return [.. quotes, .. collections, .. items];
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
