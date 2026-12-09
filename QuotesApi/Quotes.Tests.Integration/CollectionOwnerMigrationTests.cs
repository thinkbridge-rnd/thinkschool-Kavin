using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QuotesApi.Data;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class CollectionOwnerMigrationTests : IDisposable
{
    private const string MigrationBefore = "20261209062953_AddQuoteOwner";

    // Migrate to exactly this migration, so later migrations do not change what this test checks.
    private const string SecureCollectionOwnerMigration = "20261209072326_SecureCollectionOwner";

    private const string VersionA = "0b7e7f53-5c1e-4c2f-9d55-0d6a7b9a1c11";
    private const string VersionB = "7d1c2f0e-3b4a-4c5d-8e9f-a0b1c2d3e4f5";
    private const string AddedAt = "2026-01-02 03:04:05+00:00";

    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"QuotesApi.CollectionOwnerMigrationTests-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SecureCollectionOwner_KeepsCollectionsItemsAndSchema_AndClearsUntrustedOwners()
    {
        await SeedBeforeMigrationAsync();
        var rowsBefore = await ReadRowsAsync(includeCollectionOwner: false);
        var schemaBefore = await ReadSchemaAsync();

        await MigrateToAsync(SecureCollectionOwnerMigration);

        // Every row is still there with the same values (Id, Name, Version, items, quotes, users).
        Assert.Equal(rowsBefore, await ReadRowsAsync(includeCollectionOwner: false));
        Assert.Equal(
        [
            "collection|1|Favourites|" + VersionA, "collection|2|Second list|" + VersionB,
            "item|1|1|" + AddedAt, "item|1|2|" + AddedAt, "item|2|1|" + AddedAt,
            "quote|1|Ada|0", "quote|2|Bob|1", "user|7|ada@example.test"
        ], rowsBefore);

        // The old, client-supplied owners (42 and 7) are gone: every owner is NULL.
        await using (var db = CreateContext())
        {
            var owners = await db.Database.SqlQuery<string?>($"SELECT OwnerId AS Value FROM Collections ORDER BY Id").ToListAsync(Ct);
            Assert.Equal([null, null], owners);
            Assert.All(await db.Collections.ToListAsync(Ct), collection => Assert.False(collection.IsOwnedBy("internal:7")));
        }

        // Indexes and foreign keys are the same; only OwnerId changed type and nullability.
        var schemaAfter = await ReadSchemaAsync();
        Assert.Equal(schemaBefore.Indexes, schemaAfter.Indexes);
        Assert.Equal(schemaBefore.ForeignKeys, schemaAfter.ForeignKeys);
        Assert.Equal(ReplaceOwnerColumn(schemaBefore.Columns), schemaAfter.Columns);
        Assert.Contains("OwnerId|TEXT|nullable", schemaAfter.Columns);
        Assert.Contains("Version|TEXT|not null", schemaAfter.Columns);
        Assert.Empty(await ForeignKeyViolationsAsync());
    }

    [Fact]
    public async Task SecureCollectionOwner_KeepsForeignKeysAndConcurrencyWorking()
    {
        await SeedBeforeMigrationAsync();
        await MigrateToAsync(SecureCollectionOwnerMigration);

        await using var db = CreateContext();

        // The foreign key is still enforced: an item for a missing collection is refused.
        var orphan = async () => await db.Database.ExecuteSqlAsync(
            $"INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt) VALUES (99, 1, {AddedAt})", Ct);
        var error = await Assert.ThrowsAsync<SqliteException>(orphan);
        Assert.Equal(787, error.SqliteExtendedErrorCode); // SQLITE_CONSTRAINT_FOREIGNKEY

        // The cascade still works: deleting a collection deletes its items.
        await db.Database.ExecuteSqlAsync($"DELETE FROM Collections WHERE Id = 2", Ct);
        Assert.Equal(0, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM CollectionItems WHERE CollectionId = 2").SingleAsync(Ct));

        // The Version concurrency token still guards updates.
        var collection = await db.Collections.SingleAsync(c => c.Id == 1, Ct);
        await db.Database.ExecuteSqlAsync(
            $"UPDATE Collections SET Version = '11111111-2222-4333-8444-555555555555' WHERE Id = 1", Ct);
        db.Entry(collection).Property("Name").CurrentValue = "Renamed";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => db.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task SecureCollectionOwner_RollsBack_ToAnIntegerOwner_WithoutRestoringOldValues()
    {
        await SeedBeforeMigrationAsync();
        var rowsBefore = await ReadRowsAsync(includeCollectionOwner: false);
        var schemaBefore = await ReadSchemaAsync();
        await MigrateToAsync(SecureCollectionOwnerMigration);

        await MigrateToAsync(MigrationBefore);

        // Schema and data are back, except the owners: the old values were cleared by
        // Up and cannot be restored, so every collection gets 0 (no user has Id 0).
        var schemaAfterRollback = await ReadSchemaAsync();
        Assert.Equal(schemaBefore.Columns, schemaAfterRollback.Columns);
        Assert.Equal(schemaBefore.Indexes, schemaAfterRollback.Indexes);
        Assert.Equal(schemaBefore.ForeignKeys, schemaAfterRollback.ForeignKeys);
        Assert.Equal(rowsBefore, await ReadRowsAsync(includeCollectionOwner: false));
        await using (var db = CreateContext())
        {
            var owners = await db.Database.SqlQuery<int>($"SELECT OwnerId AS Value FROM Collections ORDER BY Id").ToListAsync(Ct);
            Assert.Equal([0, 0], owners);
        }

        // And it can be applied again.
        await MigrateToAsync(SecureCollectionOwnerMigration);
        Assert.Equal(rowsBefore, await ReadRowsAsync(includeCollectionOwner: false));
    }

    // ---- Interrupted migrations ----

    [Fact]
    public async Task InterruptedAfterTheCopy_LeftoverTempTable_IsDiscarded_AndTheOriginalDataWins()
    {
        // State after an interruption between the copy transaction and the swap: the
        // original table is untouched and a temp table is left behind. The leftover is
        // deliberately stale (one row, wrong name) to prove it is never used as data.
        await SeedBeforeMigrationAsync();
        var rowsBefore = await ReadRowsAsync(includeCollectionOwner: false);
        await using (var db = CreateContext())
        {
            await db.Database.ExecuteSqlAsync($"""
                CREATE TABLE "ef_temp_Collections" (
                    "Id" INTEGER NOT NULL CONSTRAINT "PK_Collections" PRIMARY KEY AUTOINCREMENT,
                    "Name" TEXT NOT NULL, "OwnerId" TEXT NULL, "Version" TEXT NOT NULL);
                INSERT INTO "ef_temp_Collections" ("Id", "Name", "OwnerId", "Version")
                VALUES (1, 'Stale partial copy', 'internal:999', '00000000-0000-0000-0000-000000000000');
                """, Ct);
        }

        await MigrateToAsync(SecureCollectionOwnerMigration);

        Assert.Equal(rowsBefore, await ReadRowsAsync(includeCollectionOwner: false));
        Assert.False(await TableExistsAsync("ef_temp_Collections"));
        await using (var db = CreateContext())
        {
            var owners = await db.Database.SqlQuery<string?>($"SELECT OwnerId AS Value FROM Collections ORDER BY Id").ToListAsync(Ct);
            Assert.Equal([null, null], owners);
        }
        Assert.Empty(await ForeignKeyViolationsAsync());
    }

    [Fact]
    public async Task LeftoverTempTable_WithoutTheOriginalTable_IsNeverDropped()
    {
        // Not reachable through the migration itself (the drop and the rename commit
        // together), but if the temp table were the only copy, the migration must stop
        // instead of discarding it.
        await SeedBeforeMigrationAsync();
        await using (var db = CreateContext())
            await db.Database.ExecuteSqlAsync($"ALTER TABLE \"Collections\" RENAME TO \"ef_temp_Collections\"", Ct);

        await using (var db = CreateContext())
        {
            var error = await Assert.ThrowsAsync<SqliteException>(
                () => db.GetService<IMigrator>().MigrateAsync(SecureCollectionOwnerMigration, Ct));
            Assert.Contains("no such table: Collections", error.Message);
            Assert.DoesNotContain(SecureCollectionOwnerMigration, await db.Database.GetAppliedMigrationsAsync(Ct));
        }

        await using (var db = CreateContext())
        {
            var survivors = await db.Database.SqlQuery<string>(
                $"SELECT Id || '|' || Name || '|' || Version AS Value FROM ef_temp_Collections ORDER BY Id").ToListAsync(Ct);
            Assert.Equal(["1|Favourites|" + VersionA, "2|Second list|" + VersionB], survivors);
        }
    }

    [Fact]
    public async Task InterruptedAfterTheSwap_RunningTheMigrationAgain_KeepsEverything()
    {
        // State after an interruption between the swap and recording the migration:
        // the rebuild is complete but EF Core will run the migration again.
        await SeedBeforeMigrationAsync();
        await MigrateToAsync(SecureCollectionOwnerMigration);
        var rowsAfterFirstRun = await ReadRowsAsync(includeCollectionOwner: true);
        var schemaAfterFirstRun = await ReadSchemaAsync();
        await using (var db = CreateContext())
            await db.Database.ExecuteSqlAsync(
                $"DELETE FROM \"__EFMigrationsHistory\" WHERE \"MigrationId\" = {SecureCollectionOwnerMigration}", Ct);

        await MigrateToAsync(SecureCollectionOwnerMigration);

        Assert.Equal(rowsAfterFirstRun, await ReadRowsAsync(includeCollectionOwner: true));
        var schema = await ReadSchemaAsync();
        Assert.Equal(schemaAfterFirstRun.Columns, schema.Columns);
        Assert.Equal(schemaAfterFirstRun.Indexes, schema.Indexes);
        Assert.Equal(schemaAfterFirstRun.ForeignKeys, schema.ForeignKeys);
        Assert.False(await TableExistsAsync("ef_temp_Collections"));
    }

    private async Task<bool> TableExistsAsync(string name)
    {
        await using var db = CreateContext();
        return await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS Value FROM sqlite_master WHERE type = 'table' AND name = {name}").SingleAsync(Ct) == 1;
    }

    // The database as it was before this change, with "existing" rows.
    private async Task SeedBeforeMigrationAsync()
    {
        await MigrateToAsync(MigrationBefore);
        await using var db = CreateContext();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO Quotes (Id, Author, Text, IsDeleted, OwnerId) VALUES (1, 'Ada', 'Active quote', 0, 'internal:7'), (2, 'Bob', 'Deleted quote', 1, NULL)", Ct);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO Users (Id, Email, PasswordHash) VALUES (7, 'ada@example.test', 'hash-1')", Ct);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO Collections (Id, Name, OwnerId, Version) VALUES (1, 'Favourites', 42, {VersionA}), (2, 'Second list', 7, {VersionB})", Ct);
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO CollectionItems (CollectionId, QuoteId, AddedAt) VALUES (1, 1, {AddedAt}), (1, 2, {AddedAt}), (2, 1, {AddedAt})", Ct);
    }

    private async Task MigrateToAsync(string migration)
    {
        await using var db = CreateContext();
        await db.GetService<IMigrator>().MigrateAsync(migration, Ct);
        Assert.Contains(migration, (await db.Database.GetAppliedMigrationsAsync(Ct)).Last());
    }

    private async Task<List<string>> ReadRowsAsync(bool includeCollectionOwner)
    {
        await using var db = CreateContext();
        var rows = new List<string>();
        rows.AddRange(includeCollectionOwner
            ? await db.Database.SqlQuery<string>($"SELECT 'collection|' || Id || '|' || Name || '|' || IFNULL(OwnerId, '<null>') || '|' || Version AS Value FROM Collections ORDER BY Id").ToListAsync(Ct)
            : await db.Database.SqlQuery<string>($"SELECT 'collection|' || Id || '|' || Name || '|' || Version AS Value FROM Collections ORDER BY Id").ToListAsync(Ct));
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT 'item|' || CollectionId || '|' || QuoteId || '|' || AddedAt AS Value FROM CollectionItems ORDER BY CollectionId, QuoteId").ToListAsync(Ct));
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT 'quote|' || Id || '|' || Author || '|' || IsDeleted AS Value FROM Quotes ORDER BY Id").ToListAsync(Ct));
        rows.AddRange(await db.Database.SqlQuery<string>(
            $"SELECT 'user|' || Id || '|' || Email AS Value FROM Users ORDER BY Id").ToListAsync(Ct));
        return rows;
    }

    private sealed record Schema(List<string> Columns, List<string> Indexes, List<string> ForeignKeys);

    private async Task<Schema> ReadSchemaAsync()
    {
        await using var db = CreateContext();
        var columns = await db.Database.SqlQuery<string>(
            $"SELECT name || '|' || type || '|' || CASE WHEN \"notnull\" = 1 THEN 'not null' ELSE 'nullable' END || CASE WHEN pk > 0 THEN '|pk' ELSE '' END AS Value FROM pragma_table_info('Collections') ORDER BY cid")
            .ToListAsync(Ct);
        var indexes = await db.Database.SqlQuery<string>(
            $"SELECT tbl_name || '|' || name AS Value FROM sqlite_master WHERE type = 'index' AND tbl_name IN ('Collections', 'CollectionItems') ORDER BY name")
            .ToListAsync(Ct);
        var foreignKeys = await db.Database.SqlQuery<string>(
            $"SELECT \"from\" || '->' || \"table\" || '.' || \"to\" || '|' || on_delete AS Value FROM pragma_foreign_key_list('CollectionItems')")
            .ToListAsync(Ct);
        return new Schema(columns, indexes, foreignKeys);
    }

    // The only intended schema difference.
    private static List<string> ReplaceOwnerColumn(List<string> columns) =>
        columns.Select(column => column == "OwnerId|INTEGER|not null" ? "OwnerId|TEXT|nullable" : column).ToList();

    private async Task<List<string>> ForeignKeyViolationsAsync()
    {
        await using var db = CreateContext();
        return await db.Database.SqlQuery<string>($"SELECT \"table\" AS Value FROM pragma_foreign_key_check").ToListAsync(Ct);
    }

    private QuoteDbContext CreateContext()
    {
        var connection = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false };
        return new QuoteDbContext(new DbContextOptionsBuilder<QuoteDbContext>().UseSqlite(connection.ToString()).Options);
    }

    public void Dispose() => File.Delete(_databasePath);
}
