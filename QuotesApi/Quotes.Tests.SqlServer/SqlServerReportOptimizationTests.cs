using System.Net.Http.Json;
using FluentAssertions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Storage;
using QuotesApi.Data;
using QuotesApi.Extensions;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Day 11 piece 2 on a real SQL Server 2022: the one-command report returns what the original
// N+1 algorithm returned, and the two migrations (narrow Author, filtered index) behave.
public sealed class SqlServerReportOptimizationTests(SqlServerContainerFixture sqlServer)
{
    private const string Route = "/api/quotes/slow-report";
    private const string InitialMigration = "20261209121432_InitialSqlServer";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SlowReport_SqlServer_MatchesOriginalAlgorithmWithOneCommand()
    {
        // Arrange: several authors, repeated authors, soft-deleted quotes, and a legacy row
        // whose Text ends in spaces (LEN() would not count them; the C# length does).
        await using var factory = new SqlServerApiFactory(sqlServer) { EnableProfilingReport = true };
        using var client = factory.CreateClient();
        await factory.WithDbContextAsync(async db =>
        {
            foreach (var (author, text, deleted) in new[]
            {
                ("Ada", "abc", false), ("Ada", "abcde", false), ("Ada", "deleted", true),
                ("Bob", "xy", false), ("Cy", "hello", false), ("Cy", "o", false),
                ("Gone", "all deleted", true), ("Zed", "z", false)
            })
            {
                var quote = Quote.Create(author, text, "internal:1").Value;
                if (deleted) quote.Delete();
                db.Quotes.Add(quote);
            }
            await db.SaveChangesAsync(Ct);
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO Quotes (Author, [Text], IsDeleted, OwnerId) VALUES (N'Bob', N'pad   ', 0, NULL)", Ct);
            return 0;
        });

        // The original algorithm, in memory: group live quotes by author, ordered by author.
        var expected = await factory.WithDbContextAsync(async db =>
            (await db.Quotes.AsNoTracking().ToListAsync(Ct))
                .GroupBy(q => q.Author)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (g.Key, g.Count(), g.Sum(q => (long)q.Text.Length), g.Max(q => q.Id)))
                .ToList());
        var commandsBefore = factory.Commands.Count;

        // Act
        var report = await client.GetFromJsonAsync<ProfilingEndpointExtensions.SlowReport>(Route, Ct);

        // Assert
        factory.Commands.Count.Should().Be(commandsBefore + 1);
        report!.Authors.Select(a => (a.Author, a.QuoteCount, a.TotalTextLength, a.LatestQuoteId))
            .Should().Equal(expected);
        report.AuthorCount.Should().Be(4);          // Gone has only deleted quotes
        report.QuoteCount.Should().Be(7);
        report.Authors.Single(a => a.Author == "Bob").TotalTextLength.Should().Be(2 + 6);
    }

    // Runs the ORIGINAL Piece 1 algorithm (DISTINCT authors, then one query per author, summed in
    // memory) beside the endpoint on Unicode, trailing-space and case-variant authors, so the
    // grouping (database collation) and ordering must match exactly.
    [Fact]
    public async Task SlowReport_SqlServer_UnicodeTrailingSpaceAndCaseAuthors_MatchOriginalImplementation()
    {
        await using var factory = new SqlServerApiFactory(sqlServer) { EnableProfilingReport = true };
        using var client = factory.CreateClient();
        await factory.WithDbContextAsync(async db =>
        {
            foreach (var (author, text) in new[]
            {
                ("Émile", "a"), ("Emile", "bb"), ("Zoë", "ccc"), ("日本語", "dddd"), ("😀 emoji", "e"),
                ("ada", "f"), ("Ada", "gg"), ("Straße", "h"), ("Ångström", "i"), ("_under", "j")
            })
                db.Quotes.Add(Quote.Create(author, text, "internal:1").Value);
            await db.SaveChangesAsync(Ct);
            // Legacy rows Quote.Create would never write: trailing spaces, and a text with trailing spaces.
            await db.Database.ExecuteSqlRawAsync(
                "INSERT INTO Quotes (Author, [Text], IsDeleted) VALUES (N'Zoë   ', N'padded  ', 0), (N'Emile', N'x   ', 0)", Ct);
            // Supplementary characters (surrogate pairs) in Text, with and without trailing spaces.
            // Parameters, so the emoji reach SQL Server as nvarchar values, not as SQL text.
            var emojiPadded = "😀🎉 hi 𝒳𠜎  ";
            var emojiOnly = "😀😀😀";
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO Quotes (Author, [Text], IsDeleted) VALUES (N'Emoji', {emojiPadded}, 0), (N'Emoji', {emojiOnly}, 0), (N'😀 emoji', {emojiPadded}, 0)", Ct);
            return 0;
        });

        var original = await factory.WithDbContextAsync(async db =>
        {
            var authors = await db.Quotes.AsNoTracking().Select(q => q.Author).Distinct().OrderBy(a => a).ToListAsync(Ct);
            var rows = new List<(string, int, long, int)>();
            foreach (var author in authors)
            {
                var quotes = await db.Quotes.AsNoTracking().Where(q => q.Author == author).ToListAsync(Ct);
                rows.Add((author, quotes.Count, quotes.Sum(q => (long)q.Text.Length), quotes.Max(q => q.Id)));
            }
            return rows;
        });

        var report = await client.GetFromJsonAsync<ProfilingEndpointExtensions.SlowReport>(Route, Ct);

        report!.Authors.Select(a => (a.Author, a.QuoteCount, a.TotalTextLength, a.LatestQuoteId)).Should().Equal(original);
        report.AuthorCount.Should().Be(original.Count);
    }

    [Fact]
    public async Task Migrations_Latest_NarrowAuthorTo200AndCreateFilteredCoveringIndex()
    {
        // Arrange + Act: starting the host runs every migration.
        await using var factory = new SqlServerApiFactory(sqlServer);
        using var client = factory.CreateClient();

        var (maxLength, filter, included) = await factory.WithDbContextAsync(async db =>
        {
            var length = await db.Database.SqlQueryRaw<int>(
                "SELECT CAST(max_length AS int) AS Value FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Quotes') AND name = 'Author'").SingleAsync(Ct);
            var def = await db.Database.SqlQueryRaw<string>(
                "SELECT filter_definition AS Value FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.Quotes') AND name = 'IX_Quotes_Author_Active'").SingleAsync(Ct);
            var cols = await db.Database.SqlQueryRaw<string>(
                "SELECT c.name AS Value FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id " +
                "JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id " +
                "WHERE i.object_id = OBJECT_ID('dbo.Quotes') AND i.name = 'IX_Quotes_Author_Active' AND ic.is_included_column = 1").ToListAsync(Ct);
            return (length, def, cols);
        });

        // Assert
        maxLength.Should().Be(400, "nvarchar(200) is 400 bytes");
        filter.Should().Be("([IsDeleted]=(0))");
        included.Should().Equal("Text");
    }

    [Fact]
    public async Task Migration_NarrowAuthor_ValueLongerThan200_FailsAndKeepsData()
    {
        await using var database = await OldSchemaDatabase.CreateAsync(sqlServer);
        var tooLong = new string('a', 201);
        await database.ExecuteAsync($"INSERT INTO Quotes (Author, [Text], IsDeleted) VALUES ({tooLong}, N't', 1)");

        var act = () => database.MigrateToLatestAsync();

        (await act.Should().ThrowAsync<SqlException>()).WithMessage("*NarrowQuoteAuthor*longer than 200*");
        (await database.ScalarAsync("SELECT CAST(MAX(LEN(Author)) AS int) AS Value FROM Quotes")).Should().Be(201, "nothing was truncated, soft-deleted rows included");
        (await database.ScalarAsync("SELECT COUNT(*) AS Value FROM sys.columns WHERE object_id = OBJECT_ID('dbo.Quotes') AND name = 'Author' AND max_length = -1"))
            .Should().Be(1, "the column is still nvarchar(max)");
    }

    [Fact]
    public async Task Migration_NarrowAuthor_ValueOfExactly200_KeepsTheValue()
    {
        await using var database = await OldSchemaDatabase.CreateAsync(sqlServer);
        var maxLength = new string('b', 200);
        await database.ExecuteAsync($"INSERT INTO Quotes (Author, [Text], IsDeleted) VALUES ({maxLength}, N't', 0)");

        await database.MigrateToLatestAsync();

        (await database.ScalarAsync("SELECT CAST(LEN(Author) AS int) AS Value FROM Quotes")).Should().Be(200);
    }

    // A database at the schema before this piece (Author is nvarchar(max), no index).
    private sealed class OldSchemaDatabase : IAsyncDisposable
    {
        private readonly SqlServerContainerFixture _sqlServer;
        private readonly string _name = SqlServerContainerFixture.NewDatabaseName();

        private OldSchemaDatabase(SqlServerContainerFixture sqlServer) => _sqlServer = sqlServer;

        public static async Task<OldSchemaDatabase> CreateAsync(SqlServerContainerFixture sqlServer)
        {
            var database = new OldSchemaDatabase(sqlServer);
            await using var db = database.NewContext();
            await db.GetService<IRelationalDatabaseCreator>().CreateAsync(Ct);
            await db.GetService<IMigrator>().MigrateAsync(InitialMigration, Ct);
            return database;
        }

        public async Task MigrateToLatestAsync()
        {
            await using var db = NewContext();
            await db.Database.MigrateAsync(Ct);
        }

        public async Task ExecuteAsync(FormattableString sql)
        {
            await using var db = NewContext();
            await db.Database.ExecuteSqlAsync(sql, Ct);
        }

        public async Task<int> ScalarAsync(string sql)
        {
            await using var db = NewContext();
            return await db.Database.SqlQueryRaw<int>(sql).SingleAsync(Ct);
        }

        private SqlServerQuoteDbContext NewContext() => new(
            new DbContextOptionsBuilder<SqlServerQuoteDbContext>().UseSqlServer(_sqlServer.ConnectionStringFor(_name)).Options);

        public async ValueTask DisposeAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1));
            await _sqlServer.DropDatabaseAsync(_name, timeout.Token);
        }
    }
}
