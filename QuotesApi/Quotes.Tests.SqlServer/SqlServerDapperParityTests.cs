using MediatR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quotes.Tests.Integration;
using QuotesApi.Data;
using QuotesApi.Features.Quotes;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Day 12 piece 2 on real SQL Server 2022: the Dapper query must return exactly what the EF query
// returns (same rows, same order, same values) and each must run one SQL command.
public sealed class SqlServerDapperParityTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Summaries_NoQuotes_BothReturnEmpty()
    {
        var (ef, dapper) = await RunBothAsync(1, 10);

        Assert.Empty(ef);
        Assert.Empty(dapper);
    }

    [Fact]
    public async Task Summaries_MixedData_BothReturnIdenticalOrderedResults()
    {
        await SeedMixedDataAsync();

        foreach (var (page, size) in new[] { (1, 10), (2, 10), (3, 10), (1, 1), (1, 100), (4, 7), (30, 1) })
        {
            var (ef, dapper) = await RunBothAsync(page, size);

            Assert.Equal(ef, dapper); // record equality, element by element, in order
            Assert.Equal(ef.Select(s => s.Id).Order(), ef.Select(s => s.Id)); // ordered by Id
        }
    }

    [Fact]
    public async Task Summaries_MixedData_HideSoftDeletedAndCountCollections()
    {
        var ids = await SeedMixedDataAsync();

        var (_, dapper) = await RunBothAsync(1, 100);

        Assert.DoesNotContain(dapper, s => s.Id == ids.SoftDeletedId);
        Assert.Equal(2, dapper.Single(s => s.Id == ids.InTwoCollectionsId).CollectionCount);
        Assert.Equal(0, dapper.Single(s => s.Id == ids.InNoCollectionId).CollectionCount);
        Assert.Equal(["internal", "entra", "unknown", "unknown"],
            dapper.Where(s => s.Author.StartsWith("owner-")).Select(s => s.OwnerType));
    }

    [Fact]
    public async Task Summaries_UnicodeCases_DapperMatchesTheSharedExpectations()
    {
        await _factory.WithDbContextAsync(async db => { await UnicodeSummaryCases.InsertAsync(db, Ct); return 0; });

        var (ef, dapper) = await RunBothAsync(1, 100);

        UnicodeSummaryCases.AssertMatches(dapper); // emoji, Tamil, trailing spaces, 80/81 boundary
        Assert.Equal(ef, dapper);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(1, 0)]
    [InlineData(1, PaginationRules.MaxSize + 1)]
    [InlineData(int.MaxValue, PaginationRules.MaxSize)]
    public async Task Summaries_InvalidPagination_BothThrowArgumentOutOfRange(int page, int size)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sender.Send(new GetQuoteSummariesQuery(page, size), Ct));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sender.Send(new GetQuoteSummariesDapperQuery(page, size), Ct));
    }

    [Fact]
    public async Task Summaries_PageBeyondTheData_BothReturnEmpty()
    {
        await SeedMixedDataAsync();

        var (ef, dapper) = await RunBothAsync(50, 100);

        Assert.Empty(ef);
        Assert.Empty(dapper);
    }

    [Fact]
    public async Task DapperSummaries_CancelledToken_Throws()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.Send(new GetQuoteSummariesDapperQuery(1, 10), cts.Token));
    }

    [Fact]
    public async Task Summaries_EachImplementation_RunsExactlyOneSqlCommand()
    {
        await SeedMixedDataAsync();
        var recorder = new CommandRecorder();
        using var recorded = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<SqlServerQuoteDbContext>(options => options.AddInterceptors(recorder))));
        await using var scope = recorded.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // EF: its command interceptor sees every command.
        recorder.Clear();
        await sender.Send(new GetQuoteSummariesQuery(1, 10), Ct);
        Assert.Single(recorder.Commands);
        Assert.Empty(db.ChangeTracker.Entries());

        // Dapper bypasses EF interceptors, so count on the SqlClient connection itself.
        var connection = (SqlConnection)db.Database.GetDbConnection();
        await connection.OpenAsync(Ct);
        connection.StatisticsEnabled = true;
        connection.ResetStatistics();
        recorder.Clear();
        await sender.Send(new GetQuoteSummariesDapperQuery(1, 10), Ct);
        var statistics = connection.RetrieveStatistics();
        Assert.Equal(1L, (long)statistics["SelectCount"]!);
        Assert.Equal(1L, (long)statistics["ServerRoundtrips"]!);
        Assert.Empty(recorder.Commands); // nothing went through EF
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task DapperSummaries_ClosedConnection_IsOpenedAndClosedAroundTheCommand()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var connection = db.Database.GetDbConnection();
        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);

        await sender.Send(new GetQuoteSummariesDapperQuery(1, 10), Ct);

        Assert.Equal(System.Data.ConnectionState.Closed, connection.State);
    }

    private async Task<(IReadOnlyList<QuoteSummaryDto> Ef, IReadOnlyList<QuoteSummaryDto> Dapper)> RunBothAsync(int page, int size)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var ef = await sender.Send(new GetQuoteSummariesQuery(page, size), Ct);
        var dapper = await sender.Send(new GetQuoteSummariesDapperQuery(page, size), Ct);
        return (ef, dapper);
    }

    private sealed record SeedIds(int SoftDeletedId, int InTwoCollectionsId, int InNoCollectionId);

    // 26 live quotes of mixed length, 4 with different owner kinds, one soft-deleted, and
    // collections that hold some of them. Written with SQL where the domain would refuse the values.
    private Task<SeedIds> SeedMixedDataAsync() => _factory.WithDbContextAsync(async db =>
    {
        var longText = new string('é', GetQuoteSummariesQueryHandler.PreviewLength + 20);
        string?[] owners = ["internal:1", "entra:11111111-1111-1111-1111-111111111111:22222222-2222-2222-2222-222222222222", null, "other:9"];
        string[] ownerAuthors = ["owner-internal", "owner-entra", "owner-none", "owner-other"];
        for (var i = 0; i < 26; i++)
        {
            var author = $"Author {i:D2}";
            var text = i % 3 == 0 ? longText : $"Quote number {i} \U0001F600 தமிழ்";
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Quotes (Author, [Text], IsDeleted, OwnerId) VALUES ({author}, {text}, 0, {"internal:1"})", Ct);
        }

        for (var i = 0; i < 4; i++)
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"INSERT INTO Quotes (Author, [Text], IsDeleted, OwnerId) VALUES ({ownerAuthors[i]}, N'Owner kinds.', 0, {owners[i]})", Ct);
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO Quotes (Author, [Text], IsDeleted, OwnerId) VALUES (N'Removed', N'Soft deleted.', 1, NULL)", Ct);

        var live = await db.Quotes.AsNoTracking().OrderBy(q => q.Id).Select(q => q.Id).ToListAsync(Ct);
        var softDeleted = await db.Quotes.IgnoreQueryFilters().Where(q => q.IsDeleted).Select(q => q.Id).SingleAsync(Ct);
        var first = new Collection("First collection", "internal:1");
        var second = new Collection("Second collection", "internal:1");
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        first.AddItem(live[0], now);
        first.AddItem(live[1], now);
        second.AddItem(live[0], now);
        second.AddItem(softDeleted, now); // a collection item may outlive its quote
        db.Collections.AddRange(first, second);
        await db.SaveChangesAsync(Ct);
        return new SeedIds(softDeleted, live[0], live[^1]);
    });

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
