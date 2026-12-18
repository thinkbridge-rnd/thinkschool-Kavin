using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QuotesApi.Data;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 11 piece 2 on SQLite: narrowing Author and adding the filtered index must keep every
// existing row, even one longer than 200 characters (SQLite does not enforce the length).
public sealed class QuoteAuthorIndexMigrationTests : IDisposable
{
    private const string MigrationBefore = "20261209072326_SecureCollectionOwner";

    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"QuotesApi.QuoteAuthorIndexMigrationTests-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task NarrowAuthorAndAddIndex_KeepExistingRowsAndCreateFilteredIndex_AndCanBeRolledBack()
    {
        var longAuthor = new string('a', 300);
        await using (var db = CreateContext())
        {
            await db.GetService<IMigrator>().MigrateAsync(MigrationBefore, Ct);
            // ExecuteSqlAsync turns the interpolated values into SQL parameters.
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Quotes (Id, Author, Text, IsDeleted) VALUES (1, 'Ada', 'x', 0), (2, {longAuthor}, 'y', 1), (3, 'Zoë 日本', 'z', 0)", Ct);
        }
        var before = await ReadRowsAsync();

        await using (var db = CreateContext())
            await db.Database.MigrateAsync(Ct);

        Assert.Equal(before, await ReadRowsAsync());
        await using (var db = CreateContext())
        {
            var indexSql = await db.Database
                .SqlQuery<string>($"SELECT sql AS Value FROM sqlite_master WHERE name = 'IX_Quotes_Author_Active'")
                .SingleAsync(Ct);
            Assert.Contains("WHERE [IsDeleted] = 0", indexSql);

            await db.GetService<IMigrator>().MigrateAsync(MigrationBefore, Ct);
            Assert.Equal(before, await ReadRowsAsync());
        }
    }

    private async Task<List<string>> ReadRowsAsync()
    {
        await using var db = CreateContext();
        return await db.Database.SqlQuery<string>(
            $"SELECT Id || '|' || Author || '|' || Text || '|' || IsDeleted AS Value FROM Quotes ORDER BY Id").ToListAsync(Ct);
    }

    private QuoteDbContext CreateContext()
    {
        var connection = new SqliteConnectionStringBuilder { DataSource = _databasePath, Pooling = false };
        return new QuoteDbContext(new DbContextOptionsBuilder<QuoteDbContext>().UseSqlite(connection.ToString()).Options);
    }

    public void Dispose() => File.Delete(_databasePath);
}
