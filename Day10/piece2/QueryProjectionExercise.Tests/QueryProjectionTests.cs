using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using QueryProjectionExercise;
using Xunit;

namespace QueryProjectionExercise.Tests;

// Read-only tests over one shared database seeded with the exact benchmark data set.
public sealed class SeededFixture : IAsyncLifetime
{
    public string Database { get; } = $"{ExerciseDatabase.NamePrefix}_Test_{Guid.NewGuid():N}";

    public async ValueTask InitializeAsync() =>
        await ExerciseDatabase.RecreateAndSeedAsync(Database, ExerciseDatabase.QuoteCount, TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await ExerciseDatabase.DropAsync(Database, TestContext.Current.CancellationToken);
}

public sealed class QueryProjectionTests : IClassFixture<SeededFixture>
{
    private const string Prefix = QuoteQueries.AuthorPrefix;
    private readonly string _db;

    public QueryProjectionTests(SeededFixture fixture) => _db = fixture.Database;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Seed_TenThousandQuotes_IsExactAndDeterministic()
    {
        await using var context = ExerciseDatabase.CreateContext(_db);

        var quotes = await context.Quotes.AsNoTracking().OrderBy(q => q.Id).ToListAsync(Ct);

        quotes.Should().HaveCount(10_000);
        quotes.Select(q => q.Id).Should().Equal(Enumerable.Range(1, 10_000));
        quotes[0].Author.Should().Be("Author 001");
        quotes[0].Text.Should().Be("Seed quote number 00001");
        quotes[9_999].Author.Should().Be("Author 000");
        quotes[9_999].Text.Should().Be("Seed quote number 10000");
        quotes.GroupBy(q => q.Author).Should().OnlyContain(g => g.Count() == 100);
    }

    [Fact]
    public async Task WholeEntityAndProjection_SameFilter_ReturnIdenticalFieldValues()
    {
        await using var wholeContext = ExerciseDatabase.CreateContext(_db);
        await using var projectedContext = ExerciseDatabase.CreateContext(_db);

        var whole = await QuoteQueries.WholeEntity(wholeContext, Prefix).ToListAsync(Ct);
        var projected = await QuoteQueries.Projected(projectedContext, Prefix).ToListAsync(Ct);

        projected.Should().HaveCount(QuoteQueries.MatchingQuoteCount);
        whole.Select(QuoteQueries.ToSummary).Should().Equal(projected);
        wholeContext.ChangeTracker.Entries().Should().BeEmpty();
        projectedContext.ChangeTracker.Entries().Should().BeEmpty();
    }

    [Fact]
    public async Task ProjectedQuery_Executed_SelectsOnlyRequiredColumns()
    {
        var wholeLog = new SqlCapture();
        var projectedLog = new SqlCapture();
        await using var wholeContext = ExerciseContextFactory.Create(_db, "Production", wholeLog);
        await using var projectedContext = ExerciseContextFactory.Create(_db, "Production", projectedLog);

        await QuoteQueries.WholeEntity(wholeContext, Prefix).ToListAsync(Ct);
        await QuoteQueries.Projected(projectedContext, Prefix).ToListAsync(Ct);

        SqlInspector.SelectedColumns(wholeLog.Single())
            .Should().BeEquivalentTo(["Id", "Author", "Text", "IsDeleted", "OwnerId"]);
        SqlInspector.SelectedColumns(projectedLog.Single())
            .Should().BeEquivalentTo(["Id", "Author", "Text"], o => o.WithStrictOrdering());
    }

    [Fact]
    public async Task ToQueryString_ProjectedQuery_SelectsTheSameColumnsAsTheExecutedSql()
    {
        var log = new SqlCapture();
        await using var context = ExerciseContextFactory.Create(_db, "Production", log);
        var query = QuoteQueries.Projected(context, Prefix);

        var queryString = query.ToQueryString();
        await query.ToListAsync(Ct);

        SqlInspector.SelectedColumns(queryString).Should().Equal(SqlInspector.SelectedColumns(log.Single()));
    }

    [Fact]
    public async Task ClientSideAndServerSideFilter_SameCriteria_ReturnEquivalentResults()
    {
        await using var clientContext = ExerciseDatabase.CreateContext(_db);
        await using var serverContext = ExerciseDatabase.CreateContext(_db);

        var client = QuoteQueries.ClientSideFiltered(clientContext, Prefix);
        var server = await QuoteQueries.ServerSideFilteredAsync(serverContext, Prefix, Ct);

        client.Quotes.Should().Equal(server.Quotes);
        client.Quotes.Should().HaveCount(QuoteQueries.MatchingQuoteCount);
    }

    [Fact]
    public async Task ClientSideFilter_AsEnumerableBeforeWhere_FetchesEveryRow()
    {
        var log = new SqlCapture();
        await using var context = ExerciseContextFactory.Create(_db, "Production", log);

        var result = QuoteQueries.ClientSideFiltered(context, Prefix);

        SqlInspector.HasWhere(log.Single()).Should().BeFalse("the filter ran in .NET, not in SQL");
        result.RowsFetchedFromDatabase.Should().Be(ExerciseDatabase.QuoteCount);
        result.Quotes.Should().HaveCount(QuoteQueries.MatchingQuoteCount);
    }

    [Fact]
    public async Task ServerSideFilter_PredicateInIQueryable_ExecutesWhereOnSqlServer()
    {
        var log = new SqlCapture();
        await using var context = ExerciseContextFactory.Create(_db, "Production", log);

        var result = await QuoteQueries.ServerSideFilteredAsync(context, Prefix, Ct);

        var sql = log.Single();
        SqlInspector.HasWhere(sql).Should().BeTrue();
        sql.Should().Contain("[q].[IsDeleted]").And.Contain("[q].[Author]");
        sql.Should().MatchRegex(@"WHERE\s+\[q\]\.\[IsDeleted\]\s*=\s*CAST\(0 AS bit\)\s+AND\s+.*\[q\]\.\[Author\]");
        result.RowsFetchedFromDatabase.Should().Be(QuoteQueries.MatchingQuoteCount);
    }

    [Fact]
    public async Task UntranslatableMethodInWhere_Executed_ThrowsInsteadOfFilteringOnClient()
    {
        await using var context = ExerciseDatabase.CreateContext(_db);

        var act = async () => await QuoteQueries.UntranslatableFilter(context).ToListAsync(Ct);

        (await act.Should().ThrowAsync<InvalidOperationException>())
            .WithMessage("*could not be translated*");
    }

    [Fact]
    public async Task UntranslatableMethodInTopLevelSelect_Executed_RunsInDotNetAndSelectsOnlyNeededColumn()
    {
        var log = new SqlCapture();
        await using var context = ExerciseContextFactory.Create(_db, "Production", log);

        var labels = await QuoteQueries.UntranslatableTopLevelProjection(context, Prefix).ToListAsync(Ct);

        labels.Should().HaveCount(QuoteQueries.MatchingQuoteCount);
        labels[0].Should().Be("<<Author 040>>");
        SqlInspector.SelectedColumns(log.Single()).Should().Equal(["Author"]);
    }
}
