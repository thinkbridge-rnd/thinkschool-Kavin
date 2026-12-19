using System.Net;
using System.Net.Http.Json;
using MediatR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Quotes.Tests.Integration;
using QuotesApi.Data;
using QuotesApi.Features.Quotes;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.SqlServer;

// Day 12 piece 1 on real SQL Server 2022: the command path persists, the query path
// projects on the server in one SELECT, and soft-deleted quotes stay hidden.
public sealed class SqlServerCqrsLiteTests(SqlServerContainerFixture sqlServer) : IAsyncDisposable
{
    private readonly SqlServerApiFactory _factory = new(sqlServer);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CreateQuote_ThroughCommandHandler_PersistsRowOwnedByTheCaller()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);

        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(" Ada ", " Hello. "), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
        var stored = await _factory.WithDbContextAsync(db => db.Quotes.AsNoTracking().SingleAsync(q => q.Id == created.Id, Ct));
        Assert.Equal("Ada", stored.Author);
        Assert.Equal("Hello.", stored.Text);
        Assert.StartsWith("internal:", stored.OwnerId);
    }

    [Fact]
    public async Task CreateQuote_InvalidInput_Returns400AndSavesNothing()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);

        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("", new string('t', Quote.MaxTextLength + 1)), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, await _factory.WithDbContextAsync(db => db.Quotes.IgnoreQueryFilters().CountAsync(Ct)));
    }

    [Fact]
    public async Task Summaries_OnSqlServer_ReturnDerivedValuesAndHideSoftDeletedQuotes()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        var longText = new string('é', GetQuoteSummariesQueryHandler.PreviewLength + 5);
        var first = await CreateQuoteAsync(client, "Ada", "Short one.");
        await CreateQuoteAsync(client, "Grace", longText);
        var removed = await CreateQuoteAsync(client, "Gone", "Deleted.");
        await _factory.WithDbContextAsync(db => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO Quotes (Author, [Text], IsDeleted, OwnerId) VALUES (N'Legacy', N'Old.', 0, NULL)", Ct));
        using var collection = await client.PostAsJsonAsync("/api/collections", new CreateCollectionRequest("Favorites"), Ct);
        var collectionId = (await collection.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!.Id;
        (await client.PostAsJsonAsync($"/api/collections/{collectionId}/items", new AddCollectionItemRequest(first.Id), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/quotes/{removed.Id}", Ct)).StatusCode);

        var summaries = (await client.GetFromJsonAsync<List<QuoteSummaryDto>>("/api/quotes/summaries", Ct))!;

        Assert.Equal(["Ada", "Grace", "Legacy"], summaries.Select(s => s.Author));
        Assert.Equal(1, summaries[0].CollectionCount);
        Assert.Equal("internal", summaries[0].OwnerType);
        Assert.False(summaries[0].IsPreviewTruncated);
        Assert.True(summaries[1].IsPreviewTruncated);
        Assert.Equal(longText[..GetQuoteSummariesQueryHandler.PreviewLength], summaries[1].Preview);
        Assert.Equal(longText.Length, summaries[1].CharacterCount);
        Assert.Equal("unknown", summaries[2].OwnerType);
    }

    [Fact]
    public async Task Summaries_OnSqlServer_RunOneSelectWithServerSideProjectionAndTrackNothing()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        await CreateQuoteAsync(client, "Ada", "One.");
        await CreateQuoteAsync(client, "Grace", "Two.");
        await CreateQuoteAsync(client, "Linus", "Three.");
        var recorder = new CommandRecorder();
        using var recorded = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<SqlServerQuoteDbContext>(options => options.AddInterceptors(recorder))));
        await using var scope = recorded.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        recorder.Clear();

        var result = await sender.Send(new GetQuoteSummariesQuery(1, 10), Ct);

        Assert.Equal(3, result.Count);
        var sql = Assert.Single(recorder.Commands); // 3 quotes, 1 command: no N+1
        TestContext.Current.TestOutputHelper?.WriteLine("GENERATED SQL (SQL Server 2022):\n" + sql);
        Assert.Contains("SELECT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OFFSET", sql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY", sql, StringComparison.Ordinal);
        Assert.Contains("[IsDeleted] = CAST(0 AS bit)", sql, StringComparison.Ordinal); // soft-delete filter in SQL
        Assert.DoesNotContain("INSERT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UPDATE", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task Summaries_OnSqlServer_UnicodeCases_MatchTheSqliteExpectations()
    {
        using var client = await _factory.CreateAuthenticatedClientAsync("ada@example.test", Ct);
        await _factory.WithDbContextAsync(async db => { await UnicodeSummaryCases.InsertAsync(db, Ct); return 0; });

        var summaries = (await client.GetFromJsonAsync<List<QuoteSummaryDto>>("/api/quotes/summaries", Ct))!;

        UnicodeSummaryCases.AssertMatches(summaries);
    }

    [Fact]
    public async Task Summaries_OnSqlServer_OverflowingPage_Returns400()
    {
        using var client = _factory.CreateClient();

        using var response = await client.GetAsync("/api/quotes/summaries?page=2147483647&size=100", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }
    [Fact]
    public async Task Summaries_OnSqlServer_NoQuotes_ReturnsEmptyArray()
    {
        using var client = _factory.CreateClient();

        var summaries = await client.GetFromJsonAsync<List<QuoteSummaryDto>>("/api/quotes/summaries", Ct);

        Assert.Empty(summaries!);
    }

    [Fact]
    public async Task SummariesQueryHandler_OnSqlServer_CancelledToken_Throws()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.Send(new GetQuoteSummariesQuery(1, 10), cts.Token));
    }

    private static async Task<QuoteResponse> CreateQuoteAsync(HttpClient client, string author, string text)
    {
        using var response = await client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(author, text), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}
