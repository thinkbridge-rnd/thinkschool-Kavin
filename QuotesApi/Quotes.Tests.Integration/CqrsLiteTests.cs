using System.Net;
using System.Net.Http.Json;
using MediatR;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using QuotesApi.Data;
using QuotesApi.Features.Quotes;
using QuotesApi.Models;
using Xunit;

namespace Quotes.Tests.Integration;

// Day 12 piece 1: command path (POST /api/quotes) and query path (GET /api/quotes/summaries),
// both through MediatR, on one database.
public sealed class CqrsLiteTests : IAsyncLifetime
{
    private readonly QuotesApiFactory _factory = new();
    private readonly CommandRecorder _recorder = new();
    private HttpClient? _client;

    private HttpClient Client => _client ?? throw new InvalidOperationException("InitializeAsync has not run.");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => _client = await _factory.CreateAuthenticatedClientAsync(Ct);

    public ValueTask DisposeAsync()
    {
        _client?.Dispose();
        return _factory.DisposeAsync();
    }

    // ---------- command path ----------

    [Fact]
    public async Task CreateQuote_ValidCommand_PersistsTrimmedQuoteOwnedByTheCaller()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new CreateQuoteRequest("  Ada ", " Small steps count. "), Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct);
        var stored = await WithDb(db => db.Quotes.AsNoTracking().SingleAsync(q => q.Id == created!.Id, Ct));
        Assert.Equal("Ada", stored.Author);
        Assert.Equal("Small steps count.", stored.Text);
        Assert.Equal(await _factory.TestUserOwnerIdAsync(Ct), stored.OwnerId);
    }

    [Theory]
    [InlineData("", "text", "author")]
    [InlineData("   ", "text", "author")]
    [InlineData("Ada", "", "text")]
    [InlineData("Ada", null, "text")]
    public async Task CreateQuote_InvalidAuthorOrText_Returns400AndSavesNothing(string? author, string? text, string field)
    {
        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(author, text), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, await WithDb(db => db.Quotes.IgnoreQueryFilters().CountAsync(Ct)));
    }

    [Theory]
    [InlineData(Quote.MaxAuthorLength + 1, 5, "author")]
    [InlineData(3, Quote.MaxTextLength + 1, "text")]
    public async Task CreateQuote_TooLong_Returns400AndSavesNothing(int authorLength, int textLength, string field)
    {
        var request = new CreateQuoteRequest(new string('a', authorLength), new string('t', textLength));

        using var response = await Client.PostAsJsonAsync("/api/quotes", request, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains($"\"{field}\"", await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(0, await WithDb(db => db.Quotes.IgnoreQueryFilters().CountAsync(Ct)));
    }

    [Fact]
    public async Task CreateQuote_WithoutToken_Returns401AndSavesNothing()
    {
        using var anonymous = _factory.CreateClient();

        using var response = await anonymous.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest("Ada", "Hi"), Ct);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await WithDb(db => db.Quotes.IgnoreQueryFilters().CountAsync(Ct)));
    }

    [Fact]
    public async Task CreateQuote_BodyOwnerField_IsIgnored()
    {
        using var response = await Client.PostAsJsonAsync(
            "/api/quotes", new { author = "Ada", text = "Hi", ownerId = "internal:999" }, Ct);

        var created = await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct);
        var stored = await WithDb(db => db.Quotes.AsNoTracking().SingleAsync(q => q.Id == created!.Id, Ct));
        Assert.Equal(await _factory.TestUserOwnerIdAsync(Ct), stored.OwnerId);
    }

    [Fact]
    public async Task CreateQuoteHandler_CancelledToken_ThrowsAndSavesNothing()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.Send(new CreateQuoteCommand("Ada", "Hi", "internal:1"), cts.Token));

        Assert.Equal(0, await WithDb(db => db.Quotes.IgnoreQueryFilters().CountAsync(Ct)));
    }

    // ---------- query path ----------

    [Fact]
    public async Task Summaries_NoQuotes_ReturnsEmptyArray()
    {
        using var response = await Client.GetAsync("/api/quotes/summaries", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty((await response.Content.ReadFromJsonAsync<List<QuoteSummaryDto>>(Ct))!);
    }

    [Fact]
    public async Task Summaries_ReturnsDenormalizedFieldsAndDerivedValues()
    {
        var longText = new string('x', GetQuoteSummariesQueryHandler.PreviewLength + 20);
        var shortQuote = await CreateQuoteAsync("Ada", "Short one.");
        await CreateQuoteAsync("Grace", longText);
        await WithDb(db => db.Database.ExecuteSqlRawAsync(
            "INSERT INTO Quotes (Author, Text, IsDeleted, OwnerId) VALUES ('Legacy', 'Old.', 0, NULL)", Ct));
        await AddToNewCollectionAsync("First list", shortQuote.Id);
        await AddToNewCollectionAsync("Second list", shortQuote.Id);

        var summaries = await GetSummariesAsync();

        Assert.Equal(["Ada", "Grace", "Legacy"], summaries.Select(s => s.Author));
        var ada = summaries[0];
        Assert.Equal(shortQuote.Id, ada.Id);
        Assert.Equal("Short one.", ada.Preview);
        Assert.False(ada.IsPreviewTruncated);
        Assert.Equal(10, ada.CharacterCount);
        Assert.Equal(2, ada.CollectionCount);
        Assert.Equal("internal", ada.OwnerType);
        var grace = summaries[1];
        Assert.Equal(longText[..GetQuoteSummariesQueryHandler.PreviewLength], grace.Preview);
        Assert.True(grace.IsPreviewTruncated);
        Assert.Equal(longText.Length, grace.CharacterCount);
        Assert.Equal(0, grace.CollectionCount);
        Assert.Equal("unknown", summaries[2].OwnerType);
    }

    [Fact]
    public async Task Summaries_SoftDeletedQuote_IsNotListed()
    {
        var kept = await CreateQuoteAsync("Keep", "Stays.");
        var removed = await CreateQuoteAsync("Gone", "Deleted.");
        using var delete = await Client.DeleteAsync($"/api/quotes/{removed.Id}", Ct);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var summaries = await GetSummariesAsync();

        Assert.Equal([kept.Id], summaries.Select(s => s.Id));
        Assert.Equal(1, await WithDb(db => db.Quotes.IgnoreQueryFilters().CountAsync(q => q.IsDeleted, Ct)));
    }

    [Fact]
    public async Task Summaries_Paging_IsOrderedByIdWithoutGapsOrRepeats()
    {
        for (var i = 1; i <= 5; i++)
            await CreateQuoteAsync($"Author {i}", $"Text {i}");

        var page1 = await GetSummariesAsync("?page=1&size=2");
        var page2 = await GetSummariesAsync("?page=2&size=2");
        var page3 = await GetSummariesAsync("?page=3&size=2");

        Assert.Equal(["Author 1", "Author 2"], page1.Select(s => s.Author));
        Assert.Equal(["Author 3", "Author 4"], page2.Select(s => s.Author));
        Assert.Equal(["Author 5"], page3.Select(s => s.Author));
    }

    [Theory]
    [InlineData("?page=0")]
    [InlineData("?size=0")]
    [InlineData("?size=101")]
    [InlineData("?page=-1&size=10")]
    [InlineData("?page=2147483647&size=100")] // the offset would overflow int
    public async Task Summaries_InvalidPaging_Returns400(string query)
    {
        using var response = await Client.GetAsync($"/api/quotes/summaries{query}", Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Summaries_RunsOneSelectAndNoWrites_AndDoesNotTrackEntities()
    {
        var quote = await CreateQuoteAsync("Ada", "Small steps.");
        await CreateQuoteAsync("Grace", "Another.");
        await AddToNewCollectionAsync("List", quote.Id);
        var before = await Snapshot();

        using var recorded = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuoteDbContext>(options => options.AddInterceptors(_recorder))));
        await using var scope = recorded.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        _recorder.Clear();

        var result = await sender.Send(new GetQuoteSummariesQuery(1, 10), Ct);

        Assert.Equal(2, result.Count);
        var command = Assert.Single(_recorder.Commands); // one round trip for 2 quotes: no N+1
        TestContext.Current.TestOutputHelper?.WriteLine("GENERATED SQL (SQLite):\n" + command);
        Assert.StartsWith("SELECT", command.TrimStart(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("INSERT", command, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UPDATE", command, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(db.ChangeTracker.Entries()); // nothing tracked
        Assert.Equal(before, await Snapshot());
    }

    // Day 12 piece 2: the Dapper query is SQL Server only; on SQLite it must refuse before any SQL runs.
    [Fact]
    public async Task DapperSummaries_OnSqlite_ThrowsNotSupportedWithoutExecutingSql()
    {
        await CreateQuoteAsync("Ada", "Small steps.");
        using var recorded = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuoteDbContext>(options => options.AddInterceptors(_recorder))));
        await using var scope = recorded.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<QuoteDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        _recorder.Clear();

        await Assert.ThrowsAsync<NotSupportedException>(() => sender.Send(new GetQuoteSummariesDapperQuery(1, 10), Ct));

        // Dapper bypasses EF's interceptor, so also prove the connection was never opened.
        Assert.Equal(System.Data.ConnectionState.Closed, db.Database.GetDbConnection().State);
        Assert.Empty(_recorder.Commands);
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(-1, 10)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 100)] // (page - 1) * size would overflow int
    public async Task SummariesQueryHandler_InvalidPaging_ThrowsWithoutQueryingTheDatabase(int page, int size)
    {
        await CreateQuoteAsync("Ada", "Hi");
        using var recorded = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.ConfigureDbContext<QuoteDbContext>(options => options.AddInterceptors(_recorder))));
        await using var scope = recorded.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        _recorder.Clear();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => sender.Send(new GetQuoteSummariesQuery(page, size), Ct));

        Assert.Empty(_recorder.Commands);
    }

    [Fact]
    public async Task Summaries_UnicodeCases_CountAndPreviewCodePointsWithoutSplittingPairs()
    {
        await WithDb(async db => { await UnicodeSummaryCases.InsertAsync(db, Ct); return 0; });

        var summaries = await GetSummariesAsync();

        UnicodeSummaryCases.AssertMatches(summaries);
    }
    [Fact]
    public async Task SummariesQueryHandler_CancelledToken_Throws()
    {
        await CreateQuoteAsync("Ada", "Hi");
        await using var scope = _factory.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            sender.Send(new GetQuoteSummariesQuery(1, 10), cts.Token));
    }

    // ---------- helpers ----------

    private async Task<QuoteResponse> CreateQuoteAsync(string author, string text)
    {
        using var response = await Client.PostAsJsonAsync("/api/quotes", new CreateQuoteRequest(author, text), Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>(Ct))!;
    }

    private async Task AddToNewCollectionAsync(string name, int quoteId)
    {
        using var created = await Client.PostAsJsonAsync("/api/collections", new CreateCollectionRequest(name), Ct);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var collection = (await created.Content.ReadFromJsonAsync<CollectionResponse>(Ct))!;
        using var added = await Client.PostAsJsonAsync(
            $"/api/collections/{collection.Id}/items", new AddCollectionItemRequest(quoteId), Ct);
        Assert.True(added.IsSuccessStatusCode, $"Add item returned {(int)added.StatusCode}.");
    }

    private async Task<List<QuoteSummaryDto>> GetSummariesAsync(string query = "")
    {
        using var response = await Client.GetAsync($"/api/quotes/summaries{query}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<List<QuoteSummaryDto>>(Ct))!;
    }

    private Task<List<string>> Snapshot() => WithDb(db => db.Quotes.IgnoreQueryFilters().AsNoTracking()
        .OrderBy(q => q.Id)
        .Select(q => q.Id + "|" + q.Author + "|" + q.Text + "|" + q.IsDeleted + "|" + q.OwnerId)
        .ToListAsync(Ct));

    private async Task<T> WithDb<T>(Func<QuoteDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<QuoteDbContext>());
    }
}
