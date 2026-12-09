using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using QuotesApi.Data;
using QuotesApi.Repositories;
using Xunit;

namespace Quotes.Tests.Integration;

public sealed class QuoteMigrationTests : IDisposable
{
    private const string MigrationBeforeSoftDelete = "20261207094843_AddCollections";

    private readonly string _databasePath =
        Path.Combine(Path.GetTempPath(), $"QuotesApi.MigrationTests-{Guid.NewGuid():N}.db");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AddQuoteSoftDelete_KeepsExistingQuotesActiveAndReadable()
    {
        var historicalText = new string('h', 1500); // longer than today's 1000 limit
        await using (var db = CreateContext())
        {
            // Build the database as it was before this change, then add "existing" rows.
            await db.GetService<IMigrator>().MigrateAsync(MigrationBeforeSoftDelete, Ct);
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Quotes (Author, Text) VALUES ('Ada', 'Existing quote'), ('Old author', {historicalText})", Ct);
        }

        await using (var db = CreateContext())
        {
            await db.Database.MigrateAsync(Ct);
        }

        await using (var db = CreateContext())
        {
            var active = await db.Database
                .SqlQuery<int>($"SELECT COUNT(*) AS Value FROM Quotes WHERE IsDeleted = 0")
                .SingleAsync(Ct);
            Assert.Equal(2, active);

            // EF Core loads rows through the private constructor without validation,
            // so a row that breaks today's length rule can still be read.
            var quotes = await db.Quotes.OrderBy(quote => quote.Id).ToListAsync(Ct);
            Assert.Collection(quotes,
                quote => Assert.Equal(("Ada", "Existing quote", false), (quote.Author, quote.Text, quote.IsDeleted)),
                quote => Assert.Equal(("Old author", historicalText, false), (quote.Author, quote.Text, quote.IsDeleted)));

            // ...and it can still be soft-deleted.
            var repository = new QuoteRepository(db, NullLogger<QuoteRepository>.Instance);
            Assert.True(await repository.DeleteAsync(quotes[1].Id, Ct));
        }

        await using (var db = CreateContext())
        {
            Assert.Equal(2, await db.Quotes.IgnoreQueryFilters().CountAsync(Ct));
            Assert.Equal(1, await db.Quotes.CountAsync(Ct));
        }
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
